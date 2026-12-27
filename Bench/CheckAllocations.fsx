// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Allocation regression gate comparing a benchmark run with the committed baseline.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Standard file header and code comments.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// Allocation regression gate: compares the BytesAllocatedPerOperation of a BenchmarkDotNet run with a committed baseline.
// Only allocations are checked (they are practically deterministic); timings on shared runners are too noisy to gate on.
//   dotnet fsi Bench/CheckAllocations.fsx <results-dir> <baseline.json>            check (exit code 1 on a regression)
//   dotnet fsi Bench/CheckAllocations.fsx <results-dir> <baseline.json> --update   rewrite the baseline from the results
// The results come from a run with `--exporters json`.

open System
open System.IO
open System.Text.Json

/// A regression is an increase beyond BOTH limits, so tiny benchmarks do not trip on a few bytes.
let relativeTolerance = 0.10
/// <summary>Absolute increase of allocated bytes that is still accepted.</summary>
let absoluteTolerance = 16.0

/// <summary>Reads the allocated bytes per operation from the BenchmarkDotNet JSON reports.</summary>
/// <param name="directory">Folder of the reports.</param>
/// <returns>Map from benchmark name to bytes.</returns>
let private readResults (directory: string) =
    [ for file in Directory.GetFiles(directory, "*-report-full*.json") do
        use document = JsonDocument.Parse(File.ReadAllText file)
        for benchmark in document.RootElement.GetProperty("Benchmarks").EnumerateArray() do
            yield benchmark.GetProperty("FullName").GetString(),
                  benchmark.GetProperty("Memory").GetProperty("BytesAllocatedPerOperation").GetDouble() ]
    |> Map.ofList

/// <summary>Checks the results against the baseline, or rewrites the baseline.</summary>
/// <param name="directory">Folder of the reports.</param>
/// <param name="baselineFile">Baseline JSON file.</param>
/// <param name="update">True to rewrite the baseline.</param>
/// <returns>Exit code: 0 ok, 1 regression or missing benchmark, 2 no report.</returns>
let private run (directory: string) (baselineFile: string) (update: bool) =
    // Allocated bytes per operation of every benchmark in the reports.
    let results = readResults directory
    if results.IsEmpty then
        eprintfn "No BenchmarkDotNet JSON report in %s" directory
        2
    elif update then
        let sorted = Collections.Generic.SortedDictionary<string, float>(Map.toSeq results |> dict)
        File.WriteAllText(baselineFile, JsonSerializer.Serialize(sorted, JsonSerializerOptions(WriteIndented = true)) + "\n")
        printfn "Baseline written: %d benchmarks -> %s" results.Count baselineFile
        0
    else
        // The baseline is a flat JSON object: benchmark name -> bytes per operation.
        let baseline =
            JsonSerializer.Deserialize<Collections.Generic.Dictionary<string, float>>(File.ReadAllText baselineFile)
            |> Seq.map (fun pair -> pair.Key, pair.Value)
            |> Map.ofSeq
        let mutable problems = 0
        // A benchmark that disappeared counts as a problem, so the gate cannot be bypassed by removing it.
        for KeyValue (name, expected) in baseline do
            match results.TryFind name with
            | None ->
                problems <- problems + 1
                printfn "MISSING     %s" name
            | Some actual when actual - expected > absoluteTolerance && actual > expected * (1.0 + relativeTolerance) ->
                problems <- problems + 1
                printfn "REGRESSION  %s: %.0f B -> %.0f B" name expected actual
            | Some actual when actual <> expected -> printfn "changed     %s: %.0f B -> %.0f B" name expected actual
            | Some _ -> ()
        for KeyValue (name, _) in results do
            if not (baseline.ContainsKey name) then printfn "new         %s (not in the baseline)" name
        printfn "%d benchmarks checked, %d problem(s)" baseline.Count problems
        if problems = 0 then 0 else 1

exit (
    match fsi.CommandLineArgs |> Array.toList |> List.tail with
    | [ directory; baseline ] -> run directory baseline false
    | [ directory; baseline; "--update" ] -> run directory baseline true
    | _ ->
        eprintfn "usage: dotnet fsi Bench/CheckAllocations.fsx <results-dir> <baseline.json> [--update]"
        2)
