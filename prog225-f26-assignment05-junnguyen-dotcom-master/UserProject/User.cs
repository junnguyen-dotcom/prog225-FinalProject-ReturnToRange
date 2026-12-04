using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UserProject;
//A tidy "did it work, and if not, why? object.
//Much friendlier than returning a bare bool, and it maps nicely onto HTTP later.
public record Result(bool Success, string Message)
{
    public static Result Ok(string message = "OK") => new(true, message);
    public static Result Fail(string message) => new(false, message);
}


//Inheritance, you inherit
//Interface, you implement
public class User : IUser
{
    public string Username { get; set; }
    public string Email { get; set; }
    //NOTE: after CreateAccount this always holds a HASH, never the real password.
    public string Password { get; set; }
    public string FName { get; set; }
    public string LName { get; set; }
    //"user" or "admin". Promote someone by editing their JSON file!
    public string Role { get; set; } = "user";
    public User(string username, string password, string email = "N/A",string fname = "N/A",string lname = "N/A")
    {
        this.Username = username;
        this.Password = password;
        this.Email = email;
        this.FName = fname;
        this.LName = lname;
    }
    //public bool DeleteAccount()
    //{
    //    throw new NotImplementedException();
    //}

    //public bool Login(string u, string p)
    //{
    //    throw new NotImplementedException();
    //}

    //public void PasswordReset()
    //{
    //    throw new NotImplementedException();
    //}

    //[JsonIgnore] = calculated from Role, so don't write it into the JSON file
    [JsonIgnore]
    public bool IsAdmin => Role == "admin";
    public bool CheckPassword(string password)
    {
        return EncHelper.VerifyPassword(password, this.Password);

    }

    public void SetPassword(string newPassword)
    {
        this.Password = EncHelper.HashPassword(newPassword);

    }

    public string SerializeObject()
    {
        //string jsonText = "";
        //jsonText = JsonSerializer.Serialize<User>(this);
        return JsonSerializer.Serialize<User>(this, UserManagement.JsonOptions);
    }
}
