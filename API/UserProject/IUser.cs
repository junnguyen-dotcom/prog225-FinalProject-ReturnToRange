using System;
using System.Collections.Generic;
using System.Text;

namespace UserProject;

//Interface just defines the method names or property names but no actual code implementation
//Lab 2: a User only knows about ITSELF (its own password). Anything that touches 
//the Users folder (login, delete, list) belongs to UserManagement.
public interface IUser
{
    //public bool Login(string username, string password);
    //public void PasswordReset();
    //public bool DeleteAccount();
    //public string SerializeObject();

    public bool CheckPassword(string password);
    public void SetPassword(string newPassword);
    public string SerializeObject();
}
