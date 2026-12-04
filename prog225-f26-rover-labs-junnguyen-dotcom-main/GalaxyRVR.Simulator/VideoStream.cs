using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace GalaxyRVR.Simulator;

/// <summary>
/// Serves http://host:9000/mjpg like the ESP32-CAM: a multipart/x-mixed-replace stream of JPEGs.
/// Instead of a camera picture each frame is a top-down view of the simulated arena.
/// </summary>
static class VideoStream
{
    const string Boundary = "123456789000000000000987654321";
    const int Width = 400, Height = 300;
    static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(100);

    public static async Task RunAsync(HttpContext context, RoverSimulation simulation, SimulatorOptions options)
    {
        context.Response.ContentType = $"multipart/x-mixed-replace;boundary={Boundary}";
        context.Response.Headers.CacheControl = "no-cache";
        var ct = context.RequestAborted;
        using var timer = new PeriodicTimer(FrameInterval);
        try
        {
            do
            {
                var jpeg = Render(simulation.Read(), options.Name);
                var header = Encoding.ASCII.GetBytes(
                    $"--{Boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n");
                await context.Response.Body.WriteAsync(header, ct);
                await context.Response.Body.WriteAsync(jpeg, ct);
                await context.Response.Body.WriteAsync("\r\n"u8.ToArray(), ct);
                await context.Response.Body.FlushAsync(ct);
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
        catch (IOException) { } // viewer went away
    }

    static byte[] Render(RoverSimulation.Snapshot s, string name)
    {
        using var bitmap = new Bitmap(Width, Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(s.Lamp ? Color.FromArgb(48, 52, 64) : Color.FromArgb(20, 24, 32));

            // Map arena centimetres to pixels, leaving room for the text bars.
            const float top = 34, bottom = 40, margin = 12;
            float scale = Math.Min((Width - 2 * margin) / (float)RoverSimulation.ArenaWidth,
                                   (Height - top - bottom) / (float)RoverSimulation.ArenaHeight);
            float ox = (Width - (float)RoverSimulation.ArenaWidth * scale) / 2;
            float oy = top + (float)RoverSimulation.ArenaHeight * scale;
            PointF P(double x, double y) => new(ox + (float)x * scale, oy - (float)y * scale);

            using var wall = new Pen(Color.FromArgb(120, 130, 150), 2);
            g.DrawRectangle(wall, ox, top, (float)RoverSimulation.ArenaWidth * scale, (float)RoverSimulation.ArenaHeight * scale);
            var box = RoverSimulation.Box;
            var boxTopLeft = P(box.X, box.Y + box.H);
            g.FillRectangle(Brushes.DimGray, boxTopLeft.X, boxTopLeft.Y, (float)box.W * scale, (float)box.H * scale);

            // Ultrasonic beam: green when clear, red when close.
            double rad = s.Heading * Math.PI / 180;
            double beam = (s.DistanceCm ?? 300) + 9;
            var nose = P(s.X, s.Y);
            var hit = P(s.X + Math.Sin(rad) * beam, s.Y + Math.Cos(rad) * beam);
            using (var beamPen = new Pen(s.DistanceCm is < 20 ? Color.OrangeRed : Color.FromArgb(90, 200, 120), 1) { DashStyle = DashStyle.Dash })
                g.DrawLine(beamPen, nose, hit);

            // Rover body: a circle in the LED colour with a heading line.
            float r = 9 * scale;
            var body = Color.FromArgb(s.R, s.G, s.B);
            if (body.R + body.G + body.B < 60) body = Color.FromArgb(200, 200, 210);
            using (var fill = new SolidBrush(body))
                g.FillEllipse(fill, nose.X - r, nose.Y - r, 2 * r, 2 * r);
            using (var headingPen = new Pen(Color.Black, 2.5f))
                g.DrawLine(headingPen, nose, P(s.X + Math.Sin(rad) * 9, s.Y + Math.Cos(rad) * 9));
            if (s.IrLeft) g.FillEllipse(Brushes.Gold, P(s.X + Math.Sin(rad - 0.7) * 11, s.Y + Math.Cos(rad - 0.7) * 11).X - 3, P(s.X + Math.Sin(rad - 0.7) * 11, s.Y + Math.Cos(rad - 0.7) * 11).Y - 3, 6, 6);
            if (s.IrRight) g.FillEllipse(Brushes.Gold, P(s.X + Math.Sin(rad + 0.7) * 11, s.Y + Math.Cos(rad + 0.7) * 11).X - 3, P(s.X + Math.Sin(rad + 0.7) * 11, s.Y + Math.Cos(rad + 0.7) * 11).Y - 3, 6, 6);

            using var font = new Font(FontFamily.GenericMonospace, 10f, FontStyle.Bold);
            using var state = new SolidBrush(s.AppState ? Color.LightGreen : Color.Khaki);
            g.DrawString($"{name}  SIMULATOR", font, Brushes.White, 8, 8);
            var stateText = s.Clients == 0 ? "NO APP" : s.AppState ? "APP" : "IDLE";
            var size = g.MeasureString(stateText, font);
            g.DrawString(stateText, font, state, Width - size.Width - 8, 8);

            var distance = s.DistanceCm is { } d ? $"{d,5:0.0} cm" : "  --- cm";
            g.DrawString($"L {s.EffectiveLeft,4} R {s.EffectiveRight,4}  tilt {s.Servo,3}  {s.Mode}", font, Brushes.White, 8, Height - 36);
            g.DrawString($"dist {distance}  IR {(s.IrLeft ? 'L' : '-')}{(s.IrRight ? 'R' : '-')}  {s.Battery:0.00} V", font, Brushes.Silver, 8, Height - 20);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, ImageFormat.Jpeg);
        return output.ToArray();
    }
}
