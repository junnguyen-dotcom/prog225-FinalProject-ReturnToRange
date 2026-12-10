using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using System.Security.Claims;
using UserApi;
using UserApi.Api;
using UserApi.OAuth;
using UserProject;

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
app.MapUserEndpoints();
app.MapGet("/api/rovers", (RoverManager manager) => manager.RoverIds)
    .RequireAuthorization("rover.read");

app.Run();

//"scope" is one space-separated string, e.g "profile users.admin"
static bool HasScope(ClaimsPrincipal user, string scope)
{
    string scopes = user.FindFirstValue("scope") ?? "";
    return scopes.Split(' ').Contains(scope);
}
