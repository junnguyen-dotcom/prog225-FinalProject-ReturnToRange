using System;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;

namespace UserProject
{
    public static class EncHelper
    {
        //PBKDF2 settings. More iterations = slower to brute force
        private const int SaltSize = 16; // 126-bit random salt
        private const int HashSize = 32; //256- bit derived key

        private const int Iterations = 100_000; 


        //LEGACY (Lab 1): unsalted SHA-256. Kept ONLY so that users who registered
        //before Lab 2 can still log in. Never use this for new passwords.
        public static string getHashSha256(string text)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(text);
            SHA256Managed hashstring = new SHA256Managed();
            byte[] hash = hashstring.ComputeHash(bytes);
            string hashString = string.Empty;
            foreach (byte x in hash)
            {
                hashString += String.Format("{0:x2}", x);
            }
            return hashString;
        }

        //Creates a salted hash in the form: pbdkf2$100000$<salt base64>$<hash base64>
        //Everything needed to verify the password later is stored in the one string,
        //which makes it perfect for a JSON data store
        public static string HashPassword(string password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);

            return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        //Checks a plain-text password against a stored hash (new OR legacy format)
        public static bool VerifyPassword (string password, string storedHash)
        {
            if (string.IsNullOrEmpty(storedHash))
            {
                return false;
            }

            if(IsLegacyHash(storedHash))
            {
                //Old Lab 1 user : compare SHA -256 hex strings
                byte[] a = Encoding.ASCII.GetBytes(getHashSha256(password));
                byte[] b = Encoding.ASCII.GetBytes(storedHash.ToLowerInvariant());
                return CryptographicOperations.FixedTimeEquals(a, b);
            }

            string[] parts = storedHash.Split('$');
            if (parts.Length != 4 || parts[0] != "pbkdf2")
                return false;

            int interations = int.Parse(parts[1]);
            byte[] salt = Convert.FromBase64String(parts[2]);
            byte[] expected = Convert.FromBase64String(parts[3]);
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, interations, HashAlgorithmName.SHA256, expected.Length);

            //FixedTimeEuqlas takes the same time whether the first or last byte differs,
            //so an attacker can't learn anything from how long the comparison took.
            return CryptographicOperations.FixedTimeEquals(actual, expected);

        }

        //A legacy hash is exactly 64 hex characters with no '$' separators
        public static bool IsLegacyHash(string storedHash)
        {
            return storedHash.Length == 64 && !storedHash.Contains('$');
        }
    }
}
