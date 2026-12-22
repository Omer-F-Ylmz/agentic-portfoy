using Nobetci.Core;
using Nobetci.Web;

Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args is ["hash-password", var password])
{
    Console.WriteLine(SecretHash.Create(password));
    return;
}
if (args is ["new-key"])
{
    Console.WriteLine(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
    return;
}

var app = NobetciApp.Create(new WebApplicationOptions { Args = args });
await NobetciApp.PrepareAsync(app);
app.Run();

public partial class Program;
