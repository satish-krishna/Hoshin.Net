# Creates a scratch workspace: one or more product repositories with a seeded bug, the host's store folder, and the driver's .poc folder.
# Usage: scripts/new-workspace.ps1 -Workspace D:\scratch\poc [-Repos product-a,product-b]
param(
    [Parameter(Mandatory)] [string] $Workspace,
    [string[]] $Repos = @('product')
)
$ErrorActionPreference = 'Stop'

if (Test-Path $Workspace) { throw "$Workspace exists; pick a new folder." }
New-Item -ItemType Directory -Force -Path $Workspace, "$Workspace/store", "$Workspace/.poc" | Out-Null
Set-Content -NoNewline -Path "$Workspace/.poc/token" -Value ([guid]::NewGuid().ToString('N'))

foreach ($name in $Repos) {
    $repo = Join-Path $Workspace $name
    New-Item -ItemType Directory -Force -Path $repo | Out-Null
    Push-Location $repo
    try {
        git init -q -b main
        dotnet new sln -n TextKit --format sln | Out-Null
        dotnet new classlib -n TextKit -o src/TextKit -f net10.0 | Out-Null
        dotnet new xunit -n TextKit.Tests -o tests/TextKit.Tests -f net10.0 | Out-Null
        Remove-Item src/TextKit/Class1.cs, tests/TextKit.Tests/UnitTest1.cs
        dotnet add tests/TextKit.Tests reference src/TextKit | Out-Null
        dotnet sln TextKit.sln add --in-root src/TextKit/TextKit.csproj tests/TextKit.Tests/TextKit.Tests.csproj | Out-Null
        if ((dotnet sln TextKit.sln list | Select-String '\.csproj').Count -ne 2) { throw 'The solution does not list both projects.' }

        # The seeded bug: words are split on a single space only, so an empty string counts as one word, runs of spaces count empty
        # words, and tabs and line breaks do not separate words at all.
        Set-Content -Path src/TextKit/WordCounter.cs -Value @'
namespace TextKit;

/// <summary>Counts the words in a piece of text.</summary>
public static class WordCounter
{
    public static int Count(string text) => text.Split(' ').Length;
}
'@
        Set-Content -Path tests/TextKit.Tests/WordCounterTests.cs -Value @'
using TextKit;

namespace TextKit.Tests;

public class WordCounterTests
{
    [Fact]
    public void Counts_two_words_separated_by_one_space() => Assert.Equal(2, WordCounter.Count("hello world"));
}
'@
        Set-Content -Path .gitignore -Value "bin/`nobj/`n"
        Set-Content -Path README.md -Value "# TextKit`n`nSmall text utilities. Build with ``dotnet build``, test with ``dotnet test``.`n"
        dotnet build -v q | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "The seeded product repository does not build." }
        git add -A
        git -c user.name=hoshin-poc -c user.email=hoshin-poc@localhost commit -q -m "chore: seed TextKit with WordCounter"
        Write-Host "created $repo"
    }
    finally { Pop-Location }
}
Write-Host "workspace ready: $Workspace"
