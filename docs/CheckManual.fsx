// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Runs every F# block of docs/MANUAL.md, so that the manual cannot drift from the library.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Usage (after `dotnet build src/ROP.fsproj -c Debug -f net8.0`):
//   dotnet fsi docs/CheckManual.fsx [--show]      --show prints the output of every block

open System
open System.Diagnostics
open System.IO
open System.Text.RegularExpressions

/// <summary>Extracts the F# code blocks of a markdown text, in order.</summary>
/// <param name="markdown">The document.</param>
/// <returns>The code of each block.</returns>
let private blocks (markdown: string) =
    [ for m in Regex.Matches(markdown.Replace("\r\n", "\n"), "^```fsharp\n(.*?)^```", RegexOptions.Multiline ||| RegexOptions.Singleline) ->
        m.Groups.[1].Value ]

/// <summary>Runs one block as a script referencing the built library, with warnings as errors.</summary>
/// <param name="library">Full path of ROP.dll.</param>
/// <param name="code">The block.</param>
/// <returns>The exit code and the combined output.</returns>
let private run (library: string) (code: string) =
    let file = Path.Combine(Path.GetTempPath(), sprintf "rop-manual-%s.fsx" (Guid.NewGuid().ToString "N"))
    try
        File.WriteAllText(file, sprintf "#r @\"%s\"\n%s" library code)
        let start = ProcessStartInfo("dotnet", sprintf "fsi --warnaserror+ \"%s\"" file)
        start.RedirectStandardOutput <- true
        start.RedirectStandardError <- true
        use running = Process.Start start
        // Both streams are read concurrently, so a full pipe cannot block the child process.
        let errors = running.StandardError.ReadToEndAsync()
        let output = running.StandardOutput.ReadToEnd()
        running.WaitForExit()
        running.ExitCode, output + errors.Result
    finally
        File.Delete file

/// <summary>Path of the Debug build of the library.</summary>
let private library = Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "src", "bin", "Debug", "net8.0", "ROP.dll"))
/// <summary>Path of the user manual.</summary>
let private manual = Path.Combine(__SOURCE_DIRECTORY__, "MANUAL.md")
/// <summary>Whether to print the output of every block.</summary>
let private show = fsi.CommandLineArgs |> Array.contains "--show"

if not (File.Exists library) then
    eprintfn "Build the library first: %s is missing" library
    exit 2

/// <summary>The F# blocks of the manual.</summary>
let private codes = blocks (File.ReadAllText manual)
/// <summary>Number of blocks that failed.</summary>
let mutable private failures = 0

for index, code in List.indexed codes do
    let exitCode, output = run library code
    if exitCode <> 0 then failures <- failures + 1
    if exitCode <> 0 || show then printfn "--- block %d (exit %d)\n%s" (index + 1) exitCode output

printfn "%d blocks run, %d failed" codes.Length failures
// A manual without blocks means the extraction is broken: that is a failure too.
exit (if failures = 0 && not codes.IsEmpty then 0 else 1)
