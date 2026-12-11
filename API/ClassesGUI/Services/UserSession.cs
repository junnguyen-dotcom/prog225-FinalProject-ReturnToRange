using System;
using System.Collections.Generic;
using System.Text;
using UserProject;

namespace ClassesGUI.Services
{
    //Remember WHO is logged in while the app is running.
    //Lab 4: holds a UserDto(from the API) instead of a User (from a JSON file), 
    //and logging in/out goes through the OAuth server

    public class UserSession
    {
        private readonly AuthService auth;
        private readonly UserApiClient api;

        public UserSession(AuthService auth, UserApiClient api)
        {
            this.auth = auth;
            this.api = api;
        }

        public UserDto? CurrentUser { get; private set; }

        public bool IsLoggedIn => CurrentUser != null;
        public bool IsAdmin => CurrentUser?.IsAdmin == true;

        //Components subsribe to this so they re-draw when someone logs in/out
        public event Action? OnChange;

        //Returns null on success, or an error message
        public async Task<string?> LoginAsync(string username, string password)
        {
            string? error = await auth.LoginAsync(username, password);
            if(error != null)
            {
                return error;
            }

            CurrentUser = await api.GetMeAsync();
            OnChange?.Invoke();
            return CurrentUser == null ? "Logged in, but couldn't load your profile" : null;
        }

        public async Task LogoutAsync()
        {
            await auth.LogoutAsync();
            CurrentUser = null;
            OnChange?.Invoke();
        }

        //Call after saving changes to the current user (e.g new first name)
        public void Refresh(UserDto u)
        {
            CurrentUser = u;
            OnChange?.Invoke();
        }

    }
}
