using UserProject;

//Make sure the clear text password goes through our encrption algorithm (SHA256)

UserManagement manager = new();

Console.WriteLine("Please enter your username");
string u1 = Console.ReadLine() ?? "";

Console.WriteLine("Please enter your password");
string p1 = Console.ReadLine() ?? "";

if (manager.LoginUser(u1, p1) != null)
{
    //If it's not null, it was read and it was confirmed
    Console.WriteLine("Login was successful");
    return;
} 
else
{
    Console.WriteLine("Login failed, please register first");
}


while (true)
{
    Console.WriteLine("Welcome to user registration");
    Console.WriteLine("Please enter a username");
    string username = Console.ReadLine() ?? "";
    Console.WriteLine("Please enter a password");
    string password = Console.ReadLine() ?? "";
    Console.WriteLine("Please confirm your password: ");
    string passwordConfirm = Console.ReadLine() ?? "";
    //Verify the passwords match, then make a new user, or spit back and error message that says passwords do not match
    if (password != passwordConfirm)
    {
        Console.WriteLine("Register failed, password do not match");
        continue;
    }

    //Lab 2: CreateAccount now tells us WHY its failed
    Result r = manager.CreateAccount(new User(username, password));
    Console.WriteLine(r.Message);
    if (r.Success)
    {
        break;
    }
    
}
