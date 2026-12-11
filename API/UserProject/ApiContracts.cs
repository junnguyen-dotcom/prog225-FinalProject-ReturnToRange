using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace UserProject
{
    //"Contracts" = the shapes of JSON that travel over HTTP between the app and the API.
    //They live in the shared class library so BOTH sides agree on them.
    //Notice: UserDto has NO Password property. Hashes never leave the server.
    public record UserDto (string Username, string Email, string FName, string LName, string Role)
    {
        public static UserDto From(User u) => new(u.Username, u.Email, u.FName, u.LName, u.Role);

        [JsonIgnore]
        public bool IsAdmin => Role == "admin";
    }

    public record RegisterRequest(string Username, string Password, string Email);
    public record UpdateProfileRequest(string FName, string LName, string Email);
    public record ChangePasswordRequest(string CurrentPassword, string NewPassword);

    public record AdminUpdateRequest(string FName, string LName, string Email, string Role);
    public record ResetPasswordRequest(string NewPassword);

    //Every non-GET endpoint answers with this, success or failure
    public record MessageResponse(string Message);

    internal class ApiContracts
    {
    }
}
