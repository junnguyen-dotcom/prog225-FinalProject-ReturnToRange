using System;
using System.Collections.Generic;
using System.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using UserProject;


namespace ClassesGUI.Services
{

    //Replace direct UserManagement calls: every action is now an HTTP request
    // to UserApim carrying "Authorization: Bearer <access token>".
    public class UserApiClient
    {
        private readonly HttpClient http;
        private readonly AuthService auth;
        public UserApiClient(HttpClient http, AuthService auth)
        {
            this.http = http;
            this.auth = auth;
        }

        //--------- no token needed ----------
        public async Task<Result> RegisterAsync(string username, string password, string email)
        {
            try
            {
                HttpResponseMessage resp = await http.PostAsJsonAsync("api/users/", new RegisterRequest(username, password, email));
                return resp.IsSuccessStatusCode ? Result.Ok("Account created") : await ToResultAsync(resp);
            }
            catch (HttpRequestException ex)
            {
                return Result.Fail("Can't reach the server: " + ex.Message);
            }
        }

        // ----------- the logged-in user --------------
        public async Task <UserDto?> GetMeAsync()
        {
            HttpResponseMessage resp = await SendAsync(HttpMethod.Get, "api/users/me");
            return resp.IsSuccessStatusCode ? await resp.Content.ReadFromJsonAsync<UserDto>() : null;
        }

        public async Task<Result> UpdateMeAsync(string fname, string lname, string email)
        {
            return await ToResultAsync(await SendAsync(HttpMethod.Put, "api/users/me",
                new UpdateProfileRequest(fname, lname, email)), "Profile saved");
        }

        public async Task<Result> ChangePasswordAsync(string current, string newPassword)
        {
            return await ToResultAsync(await SendAsync(HttpMethod.Post, "api/users/me/password", new
                ChangePasswordRequest(current, newPassword)));
        }

        public async Task<Result> DeleteMeAsync()
        {
            return await ToResultAsync(await SendAsync(HttpMethod.Delete, "api/users/me"), "Account deleted");
        }

        //------------admin------------
        public async Task<List<UserDto>> GetAllAsync()
        {
            HttpResponseMessage resp = await SendAsync(HttpMethod.Get, "api/users/");
            return resp.IsSuccessStatusCode ? (await resp.Content.ReadFromJsonAsync<List<UserDto>>())! : new List<UserDto>();
        }

        public async Task<Result> AdminUpdateAsync(UserDto u)
        {
            var body = new AdminUpdateRequest(u.FName, u.LName, u.Email, u.Role);
            return await ToResultAsync(await SendAsync(HttpMethod.Put, $"api/users/{u.Username}", body), $"Saved {u.Username}");
        }

        public async Task<Result> AdminResetPasswordAsync(string username, string newPassword)
        {
            return await ToResultAsync(await SendAsync(HttpMethod.Post, $"api/users/{username}/reset-password",
                new ResetPasswordRequest(newPassword)));
        }

        public async Task<Result> AdminDeleteAsync(string username)
        {
            return await ToResultAsync(await SendAsync(HttpMethod.Delete, $"api/users/{username}"), $"Deleted {username}");
        }

        //-----------plumbing------------------
        private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null)
        {
            string? token = await auth.GetAccessTokenAsync();
            if(token == null)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if(body != null)
            {
                request.Content = JsonContent.Create(body);
            }

            try
            {
                return await http.SendAsync(request);
            }
            catch (HttpRequestException)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
        }

        //Turns any HTTP answer into our familiar Result object
        private static async Task<Result> ToResultAsync(HttpResponseMessage resp, string successMessage = "OK")
        {
            MessageResponse? msg = null;
            if(resp.Content.Headers.ContentType?.MediaType == "application/json")
            {
                try
                {
                    msg = await resp.Content.ReadFromJsonAsync<MessageResponse>(); 
                }
                catch (System.Text.Json.JsonException)
                {

                }
            }

            if (resp.IsSuccessStatusCode)
            {
                return Result.Ok(msg?.Message ?? successMessage);
            }

            return resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized => Result.Fail("Please log in again"),
                HttpStatusCode.Forbidden => Result.Fail("You are not allowed to do that"),
                HttpStatusCode.ServiceUnavailable => Result.Fail("Can't reach the server"),
                _ => Result.Fail(msg?.Message ?? $"Request failed ({(int)resp.StatusCode})")
            };

        }
    }
}
