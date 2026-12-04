namespace RoverProject.Provided;

// =====================================================================
//  PROVIDED CODE -- you do not need to change this file.
//  It finds whole JPEG pictures in a stream of bytes. Your Camera
//  class reads the stream and decides what to do with each picture.
// =====================================================================

/// <summary>
/// Cuts a byte stream into JPEG images. Every JPEG starts with FF D8 and ends with FF D9,
/// so the splitter looks for those markers and ignores everything between pictures
/// (the MJPEG boundary lines and headers).
/// </summary>
public sealed class JpegFrameSplitter
{
    private const int MaxFrameBytes = 1024 * 1024;
    private readonly MemoryStream _frame = new();
    private bool _inFrame;
    private byte _previous;

    /// <summary>Feed in the next chunk of bytes; get back every picture that ended inside it.</summary>
    public List<byte[]> Push(ReadOnlySpan<byte> data)
    {
        var frames = new List<byte[]>();
        int frameStart = 0;

        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (!_inFrame)
            {
                if (_previous == 0xFF && b == 0xD8)
                {
                    _inFrame = true;
                    _frame.SetLength(0);
                    _frame.WriteByte(0xFF);
                    frameStart = i;
                }
            }
            else if (_previous == 0xFF && b == 0xD9)
            {
                _frame.Write(data[frameStart..(i + 1)]);
                frames.Add(_frame.ToArray());
                _inFrame = false;
            }
            _previous = b;
        }

        if (_inFrame)
        {
            _frame.Write(data[frameStart..]);
            if (_frame.Length > MaxFrameBytes)
                _inFrame = false;   // not a real picture: wait for the next FF D8
        }
        return frames;
    }
}
