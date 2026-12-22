using Esnaf.Web;

if (args is ["hash-password", var pw])
{
    Console.WriteLine(PasswordHash.Create(pw));
    return;
}

var app = EsnafApp.Create(new WebApplicationOptions { Args = args });
await EsnafApp.PrepareAsync(app);
app.Run();

public partial class Program
{
    public const string LimitMessage = EsnafApp.LimitMessage;
    public const string DailyLimitMessage = EsnafApp.DailyLimitMessage;
}
