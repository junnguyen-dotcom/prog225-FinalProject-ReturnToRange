using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using System.Security.Claims;
using UserApi;
using UserApi.Api;
using UserApi.OAuth;
using UserProject;
using System.Threading.Channels;
using RoverProject;

var builder = WebApplication.CreateBuilder(args);
//Add services to the container.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Name = "Authorization",
        In = ParameterLocation.Header
    });

    options.AddSecurityRequirement(document =>
    new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] =
            new List<string>()
    });
});

//-------- Settings + JSON data folder --------
OAuthOptions oauth = builder.Configuration.GetSection("OAuth").Get<OAuthOptions>() ?? new OAuthOptions();

string dataFolder = Path.Combine(builder.Environment.ContentRootPath, oauth.DataFolder);
byte[] signingKey = SigningKeyStore.LoadOrCreate(dataFolder);

//-------- Our JSON "database" ------------
// Same UserManagement class the MAUI app and console app use!
builder.Services.AddSingleton(new UserManagement(Path.Combine(dataFolder, "Users")));
builder.Services.AddSingleton(new ClientStore(dataFolder));
builder.Services.AddSingleton(new RefreshTokenStore(dataFolder, oauth.RefreshTokenDays));
builder.Services.AddSingleton(new JwtTokenService(signingKey, oauth));
// Store the runtime drive log in the API's Data folder.
builder.Services.AddSingleton(new DriveLog(Path.Combine(dataFolder, "drive-log.jsonl")));
// Store the estimated rover trail beside the other runtime data.
builder.Services.AddSingleton(new PoseTrailLog(Path.Combine(dataFolder, "pose-trail.jsonl")));
// Requirement 7: save each automatic return and its outcome in the Data folder.
builder.Services.AddSingleton(new ReturnHistoryLog(Path.Combine(dataFolder, "return-history.jsonl")));
// Extension: keep notification read receipts separate from the return history.
builder.Services.AddSingleton(services => new ReturnNotificationFeed(
    services.GetRequiredService<ReturnHistoryLog>(), Path.Combine(dataFolder, "notification-reads.jsonl")));
builder.Services.AddSingleton<CameraTicketStore>();
builder.Services.AddSingleton<CameraStreamHub>();
// Extension: save breadcrumb images under Data without blocking rover commands.
builder.Services.AddSingleton(services => new BreadcrumbStore(
    Path.Combine(dataFolder, "breadcrumbs"), services.GetRequiredService<ILogger<BreadcrumbStore>>()));
builder.Services.AddSingleton<RoverManager>(); 
//Thursday : add a RoverManager singleton to the DI container, so we can inject it into endpoints that need it

//---------Lab 4: CHECK the tokens we hand out----------
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    //Keep claim names exactly as we wrote them ("sub", "role", "scope")
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = oauth.Issuer,   //must match "iss"
        ValidAudience = oauth.Audience,  //must match "aud"
        IssuerSigningKey = new SymmetricSecurityKey(signingKey), // same key that signed it
        ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
        NameClaimType = "sub",
        RoleClaimType = "role",
        ClockSkew = TimeSpan.FromSeconds(30) //default is 5 minutes !
    };
});

//Policies = named rules we can attach to endpoints
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("profile", p => p
.RequireAuthenticatedUser()
.RequireAssertion(ctx => HasScope(ctx.User, "profile")))

    .AddPolicy("admin", p => p
    .RequireAuthenticatedUser()
    .RequireRole("admin")
    .RequireAssertion(ctx => HasScope(ctx.User, "users.admin")))

    .AddPolicy("users.read", p => p
    .RequireAuthenticatedUser()
    .RequireAssertion(ctx => HasScope(ctx.User, "users.read")
    || (ctx.User.IsInRole("admin") && HasScope(ctx.User, "users.admin"))))

     //Rover read enpoints (such as status and telemetry) require a signed-in user
     //whose access token includes the "rover.read" and "rover.drive" scopes. The "rover.drive" scope is for endpoints that actually move the rover.   
     .AddPolicy("rover.read", p => p
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx => HasScope(ctx.User, "rover.read")))
    .AddPolicy("rover.drive", p => p
        .RequireAuthenticatedUser()
        .RequireAssertion(ctx => HasScope(ctx.User, "rover.drive")))

    .AddPolicy("rover.admin", p => p
        .RequireAuthenticatedUser()
        .RequireRole("admin")
        .RequireAssertion(ctx => HasScope(ctx.User, "rover.admin")));



var app = builder.Build();
if(app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

await app.Services.GetRequiredService<ClientStore>().SeedAsync();
await app.Services.GetRequiredService<RoverManager>().ConnectAllAsync();

//First run only: create an admin so there is someone to log in as.
//CHANGE THIS PASSWORD after your first login!
UserManagement userMgmt = app.Services.GetRequiredService<UserManagement>();
if(userMgmt.GetAllUsers().Count == 0)
{
    User admin = new User("admin", "ChangeMe123!", "admin@example.com", "Site", "Admin");
    admin.Role = "admin";
    userMgmt.CreateAccount(admin);
}

//Order matters: first figure out WHO you are, then WHAT you may do
app.UseAuthentication();
app.UseAuthorization();


app.MapGet("/", () => "UserApi is running. POST /oauth/token to get a token.");
app.MapOAuthEndpoints();
//Register the API routes for user-related operations.
app.MapUserEndpoints(); 

// Extension: allow each driver to poll their own return notifications.
app.MapGet("/api/notifications", (bool? unreadOnly, ClaimsPrincipal user, ReturnNotificationFeed feed) =>
{
    string? driver = user.FindFirstValue("sub");
    if (string.IsNullOrWhiteSpace(driver))
        return Results.Unauthorized();
    return Results.Ok(feed.GetForDriver(driver, unreadOnly ?? false));
}).RequireAuthorization("rover.read")
  .WithSummary("List the signed-in driver's return notifications")
  .WithDescription("Requires the rover.read scope. Set unreadOnly to true to show unread notifications.");

// Extension: marking one event as read never changes another driver's feed.
app.MapPost("/api/notifications/{returnId:guid}/{eventName}/read",
    (Guid returnId, string eventName, ClaimsPrincipal user, ReturnNotificationFeed feed) =>
    {
        string? driver = user.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(driver))
            return Results.Unauthorized();
        return feed.MarkRead(driver, returnId, eventName) ? Results.NoContent() : Results.NotFound();
    }).RequireAuthorization("rover.read")
      .WithSummary("Mark a return notification as read")
      .WithDescription("Requires the rover.read scope. Only the original driver can mark their notification.");

//Register GET /api/rovers.
//ASP.Net Core supplies the shared RoverManager from depenedency injection.
//The caller's token must satisfy the "rover.read" policy
app.MapGet("/api/rovers", (RoverManager manager) => manager.RoverIds)
    .RequireAuthorization("rover.read");

// Route 2: choose the rover's current estimated position as its new home.
app.MapPut("/api/rovers/{id}/home", (string id, RoverManager manager) =>
{
    RoverManager.RouteFailure failure = manager.SetHome(id, out var status);
    return status is not null ? Results.Ok(status) : RouteError(id, failure);
}).RequireAuthorization("rover.admin")
  .WithSummary("Set the current estimated pose as home");

// Route 2: expose the estimate and its straight-line distance from the selected home.
app.MapGet("/api/rovers/{id}/pose", (string id, RoverManager manager) =>
{
    RoverManager.RouteFailure failure = manager.GetPose(id, out var status);
    return status is not null
        ? Results.Ok(new { id, status.Pose.XCm, status.Pose.YCm, status.Pose.HeadingDegrees,
            status.Home, status.DistanceFromHomeCm })
        : RouteError(id, failure);
}).RequireAuthorization("rover.read")
  .WithSummary("Get the estimated pose and distance from home");

// Route 2: the returned copy contains all recorded poses since home.
app.MapGet("/api/rovers/{id}/trail", (string id, RoverManager manager) =>
{
    RoverManager.RouteFailure failure = manager.GetTrail(id, out var trail);
    return trail is not null ? Results.Ok(trail) : RouteError(id, failure);
}).RequireAuthorization("rover.read")
  .WithSummary("Get the current trail from home");

// Route 2: a driver or admin can request the same guarded return used by the watchdog.
app.MapPost("/api/rovers/{id}/return", (string id, ClaimsPrincipal user, RoverManager manager) =>
{
    string? userId = user.FindFirstValue("sub");
    if (string.IsNullOrWhiteSpace(userId))
        return Results.Unauthorized();
    RoverManager.RouteFailure failure = manager.StartManualReturn(id, userId, user.IsInRole("admin"), out var returnId);
    return returnId is not null
        ? Results.Accepted("/api/returns", new { id, returnId, returnStarted = true })
        : RouteError(id, failure);
}).RequireAuthorization("rover.drive")
  .WithSummary("Request a return along the saved trail")
  .WithDescription("Manual return must be enabled for this rover. Requires a connected rover and fresh, clear sensors.");

// Route 2: changing settings does not enable return on a disabled rover.
app.MapGet("/api/rovers/{id}/return-settings", (string id, RoverManager manager) =>
{
    RoverManager.RouteFailure failure = manager.GetReturnSettings(id, out var settings);
    return settings is not null ? Results.Ok(settings) : RouteError(id, failure);
}).RequireAuthorization("rover.read")
  .WithSummary("Get the running return settings");

app.MapPut("/api/rovers/{id}/return-settings",
    (string id, RoverManager.ReturnSettingsUpdate update, RoverManager manager) =>
    {
        RoverManager.RouteFailure failure = manager.UpdateReturnSettings(id, update, out var settings);
        if (failure == RoverManager.RouteFailure.Disabled)
            return Results.Conflict(new { error = "Automatic return settings cannot be changed while automatic return is disabled." });
        return settings is not null ? Results.Ok(settings) : RouteError(id, failure);
    }).RequireAuthorization("rover.admin")
      .WithSummary("Update the running return settings")
      .WithDescription("Changes last until the API restarts; automatic return must already be enabled.");

// Route 2: return one summary per attempt, including in-progress and older records.
app.MapGet("/api/returns", (ReturnHistoryLog history) => Results.Ok(history.GetAll()))
    .RequireAuthorization("rover.read")
    .WithSummary("Get return history for all rovers");

// Extension: list saved pictures and report any missed captures for this rover.
app.MapGet("/api/rovers/{id}/breadcrumbs", (string id, RoverManager manager, BreadcrumbStore store) =>
{
    if (!manager.TryGetRover(id, out var rover) || rover is null)
        return Results.NotFound();
    return Results.Ok(new
    {
        breadcrumbs = store.List(id),
        status = store.GetStatus(id),
        poseAvailable = rover.EstimatedPose is not null,
        cameraRunning = rover.Camera?.IsRunning ?? false,
        cameraError = rover.Camera?.LastError
    });
}).RequireAuthorization("rover.read")
  .WithSummary("List a rover's camera breadcrumbs")
  .WithDescription("Requires rover.read. Photos are captured at estimated outbound metre intervals.");

// Extension: require rover.read and check rover ownership before returning an image.
app.MapGet("/api/rovers/{id}/breadcrumbs/{breadcrumbId:guid}/image",
    (string id, Guid breadcrumbId, RoverManager manager, BreadcrumbStore store) =>
    {
        if (!manager.TryGetRover(id, out _))
            return Results.NotFound();
        string? path = store.GetImagePath(id, breadcrumbId);
        return path is null ? Results.NotFound() : Results.File(path, "image/jpeg");
    }).RequireAuthorization("rover.read")
      .WithSummary("Get a breadcrumb image")
      .WithDescription("Requires rover.read. Use an ID from the rover's breadcrumb list.");

//Regirster GET /api/rovers/{id}/status,
//The {id} part of the URL becomes the "id" parameter.
app.MapGet("/api/rovers/{id}/status", (string id, RoverManager manager) =>
{
    //Look up the configured rover with this ID.
    //If it doesn't exist, respond with HTTP 404 Not Found.
    if (!manager.TryGetRover(id, out var rover) || rover is null)
        return Results.NotFound(new { error = $"Rover '{id}' was not found." });

    //If found, respond with HTTP 200 OK and basic connection/status details
    return Results.Ok(new
    {
        id,                        //The ID from the URL, e.g "simulator-1"
        rover.IsConnected,         //Whether the API is connected to this rover
        rover.Host,                //The configured host, e.g "localhost"
        rover.FramesReceived,      // Number of telemetry frames received
        rover.BadFrames,           //Number of invalid/dropped frames.
        estimatedPose = rover.EstimatedPose //Null until this rover has calibration measurements configured.
    });
    //Both the success and not-found responses require the "rover.read" scope.
}).RequireAuthorization("rover.read");

// Register GET /api/rovers/{id}/telemetry.
app.MapGet("/api/rovers/{id}/telemetry", (string id, RoverManager manager) =>
{
    // Find the rover; return 404 if the requested ID isn't configured.
    if (!manager.TryGetRover(id, out var rover) || rover is null)
        return Results.NotFound(new { error = $"Rover '{id}' was not found." });

    // Return the rover's current sensor readings.
    return Results.Ok(new
    {
        id,
        rover.Distance,
        rover.IrLeft,
        rover.IrRight,
        rover.Battery
    });
})
// Require the same rover-reading permission as the other GET endpoints.
.RequireAuthorization("rover.read");

// Accept a drive command from the current controller.
app.MapPost("/api/rovers/{id}/drive",
    (string id, DriveCommand command, ClaimsPrincipal user, RoverManager manager) =>
    {
        if (!manager.TryGetRover(id, out var rover) || rover is null)
            return Results.NotFound(new { error = $"Rover '{id}' was not found." });

        // Keep commands within Rover's documented -100 to 100 range.
        if (command.Left is < -100 or > 100 || command.Right is < -100 or > 100)
            return Results.BadRequest(new { error = "Motor values must be between -100 and 100." });

        string? userId = user.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId))
            return Results.Unauthorized();

        // Requirement 6: use the token's admin role when checking who may take over a return.
        if (!manager.TryDrive(id, userId, command.Left, command.Right, user.IsInRole("admin"), out var failure))
        {
            // A disconnected rover cannot accept a drive command; it is not an ownership conflict.
            if (failure == RoverManager.DriveFailure.Disconnected)
                return Results.Json(new { error = $"Rover '{id}' is disconnected." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            if (failure == RoverManager.DriveFailure.RoverNotFound)
                return Results.NotFound(new { error = $"Rover '{id}' was not found." });
            return Results.Conflict(new { error = "Another driver currently controls this rover." });
        }

        return Results.Ok(new { id, command.Left, command.Right });
    })
.RequireAuthorization("rover.drive");

// Requirement 5: any authenticated user can stop and cancel an automatic return.
app.MapPost("/api/rovers/{id}/stop",
    (string id, ClaimsPrincipal user, RoverManager manager) =>
    {
        string? userId = user.FindFirstValue("sub");
        if (string.IsNullOrWhiteSpace(userId))
            return Results.Unauthorized();

        if (!manager.StopAndRelease(id, userId, out var failure))
        {
            // Local motor state is cleared, but a disconnected physical rover cannot confirm the stop.
            if (failure == RoverManager.StopFailure.Disconnected)
                return Results.Json(new { error = $"Rover '{id}' is disconnected; its physical stop cannot be confirmed." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            return Results.NotFound(new { error = $"Rover '{id}' was not found." });
        }

        // The rover protocol does not acknowledge that a physical stop occurred.
        return Results.Ok(new { id, stopRequested = true });
    })
.RequireAuthorization();

//Camera ticket
// An authenticated viewer requests a short-lived ticket for one rover.
app.MapPost("/api/rovers/{id}/camera-ticket",
    (string id, RoverManager manager, CameraTicketStore tickets) =>
    {
        if (!manager.TryGetRover(id, out var rover) || rover is null)
            return Results.NotFound(new { error = $"Rover '{id}' was not found." });

        if (rover.Camera is null)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

        var issued = tickets.Issue(id);

        // Return a relative stream URL; the client adds the API's base address.
        string streamUrl =
            $"/api/rovers/{Uri.EscapeDataString(id)}/camera/stream" +
            $"?ticket={Uri.EscapeDataString(issued.Token)}";

        return Results.Ok(new
        {
            ticket = issued.Token,
            expiresAt = issued.ExpiresAt,
            streamUrl
        });
    })
.RequireAuthorization("rover.read");

// The image URL uses the ticket instead of an Authorization header.
app.MapGet("/api/rovers/{id}/camera/stream",
    async (string id, string ticket, HttpContext context,
        RoverManager manager, CameraTicketStore tickets, CameraStreamHub cameraHub) =>
    {
        CancellationToken ct = context.RequestAborted;

        if (!tickets.IsValid(ticket, id))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!manager.TryGetRover(id, out var rover) || rover is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        Camera? camera = rover.Camera;
        if (camera is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        // Give each viewer a small buffer; slow viewers get the newest frame, not a backlog.
        Channel<byte[]> frames = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });

        // This viewer receives copies of frames from the one shared camera reader.
        Action<byte[]> onFrame = jpeg => frames.Writer.TryWrite(jpeg);
        camera.FrameReceived += onFrame;

        async Task WriteFrameAsync(byte[] jpeg)
        {
            await context.Response.WriteAsync(
                $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {jpeg.Length}\r\n\r\n", ct);
            await context.Response.Body.WriteAsync(jpeg.AsMemory(), ct);
            await context.Response.WriteAsync("\r\n", ct);
            await context.Response.Body.FlushAsync(ct);
        }

        try
        {
            cameraHub.EnsureStarted(camera);

            // Wait for the first image so we can return a useful error if the camera is unavailable.
            using var firstFrameTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            firstFrameTimeout.CancelAfter(Camera.StallTimeout);

            byte[] firstFrame;
            try
            {
                firstFrame = await frames.Reader.ReadAsync(firstFrameTimeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(
                    new { error = camera.LastError ?? "No camera frame arrived before the timeout." }, ct);
                return;
            }

            context.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
            context.Response.Headers["Cache-Control"] = "no-store";

            await WriteFrameAsync(firstFrame);

            // Keep sending new frames until the viewer closes the connection.
            await foreach (byte[] jpeg in frames.Reader.ReadAllAsync(ct))
                await WriteFrameAsync(jpeg);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The viewer disconnected; stop sending frames to this viewer.
        }
        finally
        {
            camera.FrameReceived -= onFrame;
            frames.Writer.TryComplete();
        }
    });
app.Run();

//"scope" is one space-separated string, e.g "profile users.admin"
static bool HasScope(ClaimsPrincipal user, string scope)
{
    string scopes = user.FindFirstValue("scope") ?? "";
    return scopes.Split(' ').Contains(scope);
}

// Explain rejected route operations without claiming that a rover moved or stopped.
static IResult RouteError(string id, RoverManager.RouteFailure failure) => failure switch
{
    RoverManager.RouteFailure.RoverNotFound => Results.NotFound(new { error = $"Rover '{id}' was not found." }),
    RoverManager.RouteFailure.Disconnected => Results.Json(new { error = "The rover is disconnected." },
        statusCode: StatusCodes.Status503ServiceUnavailable),
    RoverManager.RouteFailure.NotDriver => Results.Json(new { error = "Only the last driver or an admin can start the return." },
        statusCode: StatusCodes.Status403Forbidden),
    RoverManager.RouteFailure.InvalidSettings => Results.BadRequest(new { error = "Quiet time and home radius must be positive; return power must be from 10 to 100." }),
    RoverManager.RouteFailure.Uncalibrated => Results.Conflict(new { error = "The rover has no calibration or estimated pose." }),
    RoverManager.RouteFailure.Disabled => Results.Conflict(new { error = "Return is disabled in this rover's configuration." }),
    RoverManager.RouteFailure.Busy => Results.Conflict(new { error = "The rover is moving or a return is still active." }),
    RoverManager.RouteFailure.NoTrail => Results.Conflict(new { error = "The rover is already at home or has no return trail." }),
    RoverManager.RouteFailure.UnsafeSensors => Results.Conflict(new { error = "Fresh, clear obstacle sensor readings are required." }),
    _ => Results.Problem("The route operation could not be completed.")
};
