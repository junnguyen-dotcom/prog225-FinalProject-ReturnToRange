using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UserProject
{
    public class UserManagement
    {
        //Pretty-printed JSON so we can open the files and read them
        public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        //ONE lock shared by every UserManagement object in the program. 
        //Only one thread at a time may write a user file.
        private static readonly object fileLock = new();

        private readonly string userFolder;
        public UserManagement(string userFolder = "Users")
        {
            this.userFolder = userFolder;
            if (!Directory.Exists(userFolder))
            {
                Directory.CreateDirectory(userFolder);
            }
        }

        //Where the JSON files live (handy to display for debugging)
        public string UserFolder => Path.GetFullPath(userFolder);

        //Only letters, digits, _ and -; 3 to 32 characters 
        //This stops usernames like "../../Windows/evil" from escaping our folder!
        public static bool IsValidUsername(string ? username)
        {
            return username != null && Regex.IsMatch(username, "^[A-Za-z0-9_-]{3,32}$");
        }

        //Helper method to find the full path for a user
        public string GetUserPath(string username)
        {
            if (!IsValidUsername(username))
            {
                throw new ArgumentException("Invalid username", nameof(username));
                //Lower-case so "Derek" and "derek" are the same account on every OS
            }
            return Path.Combine(userFolder, username.ToLowerInvariant() + ".json");
        }

        public bool UserExists(string username)
        {
            return IsValidUsername(username) && File.Exists(GetUserPath(username));
        }

        public User? LoginUser(string username, string password)
        {
            User? tmp = GetUser(username);
            if(tmp == null || !tmp.CheckPassword(password))
            {
                return null;
            }

            //Upgrade old Lab 1 SHA-256 hashes to salted PBKDf2 the first time they log in
            if (EncHelper.IsLegacyHash(tmp.Password))
            {
                tmp.SetPassword(password);
                Save(tmp);
            }
            return tmp;
        }

        public Result CreateAccount(User u)
        {
            if (!IsValidUsername(u.Username))
            {
                return Result.Fail("Username must be 3-32 letters, numbers, _ or -");
            }

            if(string.IsNullOrEmpty(u.Password) || u.Password.Length < 8)
            {
                return Result.Fail("Password must be at least 8 characters");
            }

            lock (fileLock)
            {
                //Answering the old question: "What if a user already exists ?"
                if (File.Exists(GetUserPath(u.Username)))
                {
                    return Result.Fail("That username is already taken");
                }

                u.SetPassword(u.Password); // hash it before it ever touches the disk
                Save(u);
            }
            return Result.Ok("Account created");
        }

        public User? GetUser(string username)
        {
            if (!UserExists(username))
            {
                return null;
            }

            //load the user
            string tmpText = File.ReadAllText(GetUserPath(username));
            //Deserialize
            return JsonSerializer.Deserialize<User>(tmpText, JsonOptions);
        }

        //Get a list of all users
        public List<User> GetAllUsers()
        {
            List<User> ret = new();
            //Every .json file in our users directory maps to a registered user
            foreach(string file in Directory.GetFiles(userFolder, "*.json"))
            {
                string tmpText = File.ReadAllText(file);
                User? tmp = JsonSerializer.Deserialize<User>(tmpText, JsonOptions);
                if(tmp != null)
                {
                    ret.Add(tmp);
                }
            }
            return ret.OrderBy(u => u.Username).ToList();
        }

        //Save changes to an existing user (profile fields, role, ...)
        public bool UpdateUser(User u)
        {
            //Make sure we don't call this on a user that doesn't exist
            if (!UserExists(u.Username))
            {
                return false;
            }
            Save(u);
            return true;
        }

        //The user changes their OWN password, so they must prove they know the old one.
        public Result ChangePassword(string username, string currentPassword, string newPassword)
        {
            User? u = LoginUser(username, currentPassword);
            if(u == null)
            {
                return Result.Fail("Current password is incorrect");
            }
            if(newPassword.Length < 8)
            {
                return Result.Fail("New passowrd must be at least 8 characters");
            }

            u.SetPassword(newPassword);
            Save(u);
            return Result.Ok("Password changed  ");
        }

        //An ADMIN resets someone else's password (no old password needed)
        public Result ResetPassword(string username, string newPassword)
        {
            User? u = GetUser(username);
            if(u == null)
            {
                return Result.Fail("No such user");

            }
            if(newPassword.Length < 8)
            {
                return Result.Fail("New password must be at least 8 characters");

            }

            u.SetPassword(newPassword);
            Save(u);
            return Result.Ok("Password reset");

        }

        public bool DeleteUser(string username)
        {
            if (!UserExists(username))
            {
                return false;
            }
            lock (fileLock)
            {
                File.Delete(GetUserPath(username));
            }

            return true;

        }

        //Write to a temp file first, then swap it in 
        //If the program crashes mid-write , the old file is still intact.
        private void Save(User u)
        {
            string path = GetUserPath(u.Username);
            string tmpPath = path + ".tmp";
            lock (fileLock)
            {
                File.WriteAllText(tmpPath, u.SerializeObject());
                File.Move(tmpPath, path, overwrite: true);
            }
        }
        
    }
}
