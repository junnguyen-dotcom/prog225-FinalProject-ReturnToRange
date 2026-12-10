using System;
using System.Collections.Generic;
using System.Text;

namespace UserProject
{
    //A tidy "did it work, and if not, why? object.
    //Much friendlier than returning a bare bool, and it maps nicely onto HTTP later.
    public record Result(bool Success, string Message)
    {
        public static Result Ok(string message = "OK") => new(true, message);
        public static Result Fail(string message) => new(false, message);
    }

}
