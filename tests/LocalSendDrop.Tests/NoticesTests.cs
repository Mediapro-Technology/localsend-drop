using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

/// <summary>Everything bundled with the app is named, with its licence, and the texts are put in the package.</summary>
public class NoticesTests
{
    static string Repo([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void EveryPackage_IsNamed()
    {
        var notices = File.ReadAllText(Path.Combine(Repo(), "THIRD-PARTY-NOTICES.txt"));
        var packages = Regex.Matches(File.ReadAllText(Path.Combine(Repo(), "LocalSendDrop.csproj")), "PackageReference Include=\"([^\"]+)\" Version=\"([^\"]+)\"");
        Assert.NotEmpty(packages);
        foreach (Match p in packages) Assert.Contains($"{p.Groups[1].Value} {p.Groups[2].Value}", notices);
        foreach (var name in new[] { ".NET Runtime", "ASP.NET Core", "Windows Desktop", "C#/WinRT", "Permission is hereby granted" }) Assert.Contains(name, notices);
    }

    [Theory, InlineData("LICENSE"), InlineData("THIRD-PARTY-NOTICES.txt")]
    public void ThePackage_ContainsIt(string file)
    {
        Assert.True(File.Exists(Path.Combine(Repo(), file)));
        Assert.Contains($"$root\\{file}", File.ReadAllText(Path.Combine(Repo(), "shell", "build.ps1")));
    }
}
