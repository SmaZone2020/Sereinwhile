using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.AI;

const string SyntheticText = "SW-0001 synthetic compatibility probe";

if (args.Length == 0)
{
    if (!RunSmokeCheck(out var smokeError))
    {
        Console.Error.WriteLine(smokeError);
        return 1;
    }

    Console.WriteLine($"WebApplication assembly version: {GetInformationalVersion(typeof(WebApplication))}; ChatMessage assembly version: {GetInformationalVersion(typeof(ChatMessage))}.");
    return 0;
}

if (args.Length == 1 && args[0] == "--serve")
{
    if (!RunSmokeCheck(out var smokeError))
    {
        Console.Error.WriteLine(smokeError);
        return 1;
    }

    string baseDirectory = AppContext.BaseDirectory;
    string webRoot = Path.Combine(baseDirectory, "wwwroot");
    string indexPath = Path.Combine(webRoot, "index.html");

    if (!Directory.Exists(webRoot) || !File.Exists(indexPath))
    {
        Console.Error.WriteLine($"Missing static build: expected {indexPath}.");
        return 1;
    }

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        ContentRootPath = baseDirectory,
        WebRootPath = webRoot,
        Args = Array.Empty<string>()
    });

    var app = builder.Build();
    app.UseDefaultFiles();
    app.UseStaticFiles();

    await app.RunAsync();
    return 0;
}

Console.Error.WriteLine("Unknown arguments. Use no arguments for the smoke check or --serve to host the static build.");
return 2;

bool RunSmokeCheck(out string error)
{
    var message = new ChatMessage(ChatRole.User, SyntheticText);
    if (!message.Role.Equals(ChatRole.User))
    {
        error = $"Smoke check failed: expected role {ChatRole.User}, got {message.Role}.";
        return false;
    }

    if (!string.Equals(message.Text, SyntheticText, StringComparison.Ordinal))
    {
        error = $"Smoke check failed: expected text '{SyntheticText}', got '{message.Text}'.";
        return false;
    }

    error = string.Empty;
    return true;
}

string GetInformationalVersion(Type type)
{
    var assembly = type.Assembly;
    return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString()
        ?? "unknown";
}
