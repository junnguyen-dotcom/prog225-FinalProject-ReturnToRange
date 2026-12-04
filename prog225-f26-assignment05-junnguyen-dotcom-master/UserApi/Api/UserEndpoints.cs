using System.Runtime.CompilerServices;
using System.Security.Claims;
using UserApi.OAuth;
using UserProject;

namespace UserApi.Api
{
    //The "Resource Server" part: the actual user API, protected by our access tokens.
    public static class UserEndpoints
    {
        public static void MapUserEndpoints(this WebApplication app)
        {
            RouteGroupBuilder api = app.MapGroup("/api/users");

            //----Anyone (no token): create an account ----
            api.MapPost("/", Register).AllowAnonymous();


            //----Logged-in user, token must have the "profile" scope ----
            api.MapGet("/me", GetMe).RequireAuthorization("profile");
            api.MapPut("/me", UpdateMe).RequireAuthorization("profile");
            api.MapPost("/me/password", ChangeMyPassword).RequireAuthorization("profile");
            api.MapDelete("/me", DeleteMe).RequireAuthorization("profile");

            //----Reading the whole list: admins, orthe report-bot robot----
            api.MapGet("/", GetAll).RequireAuthorization("users.read");

            //----Admin only -----
            api.MapPut("/{username}", AdminUpdate).RequireAuthorization("admin");
            api.MapPost("/{username}/reset-password", AdminResetPassword).RequireAuthorization("admin");
            api.MapDelete("/{username}", AdminDelete).RequireAuthorization("admin");
        }

        //The "sub" claim inside the tken = the username. The middleware already
        //checked the signature, so we can trust it.
        private static string Me(ClaimsPrincipal principal) => principal.FindFirstValue("sub")!;

        private static IResult Register(RegisterRequest req, UserManagement users)
        {
            Result r = users.CreateAccount(new User(req.Username, req.Password, req.Email));
            if (!r.Success)
            {
                return Results.BadRequest(new MessageResponse(r.Message));
            }

            User created = users.GetUser(req.Username)!;
            return Results.Created($"/api/users/{created.Username}", UserDto.From(created));
        }

        private static IResult GetMe(ClaimsPrincipal principal, UserManagement users)
        {
            //The token may outlive that account (deleted 5 minutes ago) - always re-check the JSON
            User? u = users.GetUser(Me(principal));
            return u == null ? Results.NotFound() : Results.Ok(UserDto.From(u));
        }

        private static IResult UpdateMe(UpdateProfileRequest req, ClaimsPrincipal principal, UserManagement users)
        {
            User? u = users.GetUser(Me(principal));
            if(u == null)
            {
                return Results.NotFound();
            }
            //Copy ONLY the fields a user may change. They can't make themselves admin!
            u.FName = req.FName;
            u.LName = req.LName;
            u.Email = req.Email;
            users.UpdateUser(u);
            return Results.Ok(UserDto.From(u));
        }

        private static async Task<IResult> ChangeMyPassword(ChangePasswordRequest req, ClaimsPrincipal principal,
            UserManagement users, RefreshTokenStore refreshTokens)
        {
            Result r = users.ChangePassword(Me(principal), req.CurrentPassword, req.NewPassword);
            if (!r.Success)
            {
                return Results.BadRequest(new MessageResponse(r.Message));
            }

            //New password =sign out every OTHER device that had a refresh token
            await refreshTokens.RevokeAllForUserAsync(Me(principal));
            return Results.Ok(new MessageResponse(r.Message));
        }

        private static async Task<IResult> DeleteMe(ClaimsPrincipal principal, UserManagement users, RefreshTokenStore refreshTokens)
        {
            if (!users.DeleteUser(Me(principal)))
            {
                return Results.NotFound();
            }
            await refreshTokens.RevokeAllForUserAsync(Me(principal));
            return Results.NoContent();
        }

        private static IResult GetAll(UserManagement users)
        {
            return Results.Ok(users.GetAllUsers().Select(UserDto.From));
        }

        private static IResult AdminUpdate(string username, AdminUpdateRequest req, UserManagement users)
        {
            if(req.Role != "user" && req.Role != "admin")
            {
                return Results.BadRequest(new MessageResponse("Role must be 'user' or 'admin'"));
            }

            User? u = users.GetUser(username);
            if(u == null)
            {
                return Results.NotFound();
            }

            u.FName = req.FName;
            u.LName = req.LName;
            u.Email = req.Email;
            u.Role = req.Role;
            users.UpdateUser(u);
            return Results.Ok(UserDto.From(u));
        }

        private static async Task<IResult> AdminResetPassword(string username, ResetPasswordRequest req,
            UserManagement users, RefreshTokenStore refreshTokens)
        {
            Result r = users.ResetPassword(username, req.NewPassword);
            if(!r.Success)
            {
                return Results.BadRequest(new MessageResponse(r.Message));
            }
            await refreshTokens.RevokeAllForUserAsync(username);
            return Results.Ok(new MessageResponse(r.Message));
        }

        private static async Task<IResult> AdminDelete(string username, ClaimsPrincipal principal, 
            UserManagement users, 
            RefreshTokenStore refreshTokens)
        {
            if(string.Equals(username, Me(principal), StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new MessageResponse("Admin can't delete themselves here"));
            }
            if (!users.DeleteUser(username))
            {
                return Results.NotFound();
            }

            await refreshTokens.RevokeAllForUserAsync(username);
            return Results.NoContent();
        }
    }
}
