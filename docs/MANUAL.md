# Ganfoss.ROP user manual

This manual is for F# developers who want to use Ganfoss.ROP in an application. It follows the problems you meet, in the order you usually meet them. For the complete list of functions see the [API reference](../README.md#5-api-reference).

Every `fsharp` block below is a complete script: it is extracted and executed by [`CheckManual.fsx`](CheckManual.fsx) on every CI run.

## Contents

1. [First steps](#1-first-steps)
2. [Stop at the first error, or collect them all](#2-stop-at-the-first-error-or-collect-them-all)
3. [Warnings](#3-warnings)
4. [Working with collections](#4-working-with-collections)
5. [Validating records](#5-validating-records)
6. [Calling the outside world](#6-calling-the-outside-world)
7. [Testing](#7-testing)
8. [A complete example: a heat exchanger](#8-a-complete-example-a-heat-exchanger)
9. [Common problems](#9-common-problems)

## 1. First steps

Install the package. It targets .NET 8 and .NET 10.

```bash
dotnet add package Ganfoss.ROP
```

A function that can fail returns a `Returns<'T,'Message>`:

- `Success (value, warnings)`: there is a value, possibly with remarks;
- `Failure errors`: there is no value, only the reasons.

Define your messages as a union type, not as strings: the compiler then tells you when a case is not handled, and tests can match on them.

```fsharp
open ROP

type Message =
    | NotPositive of name: string * value: float

let positive name value =
    if value > 0.0 then Returns.ok value
    else Returns.fail (NotPositive (name, value))

// Leave the railway only at the edge of the program (UI, console, web response).
let show result =
    match result with
    | Success (value, _) -> sprintf "value %.1f" value
    | Failure errors -> sprintf "errors %A" errors

printfn "%s" (show (positive "diameter" 0.5))     // value 0.5
printfn "%s" (show (positive "diameter" -1.0))    // errors [NotPositive ("diameter", -1.0)]
```

## 2. Stop at the first error, or collect them all

This is the most important choice you make.

| Situation | Use | Behaviour |
| --- | --- | --- |
| A step needs the result of the previous one | `>>=`, `>=>`, `let!` | stops at the first failure |
| Checks are independent of each other | `&&&`, `and!`, `<!>`/`<*>` | runs all, collects every error |

The operators need their own `open`: `open ROP.Returns.Operators`.

```fsharp
open ROP
open ROP.Returns.Operators

let notBlank (s: string) = if s.Trim() <> "" then Returns.ok s else Returns.fail "blank"
let short (s: string) = if s.Length <= 5 then Returns.ok s else Returns.fail "too long"
let lower (s: string) = if s = s.ToLowerInvariant() then Returns.ok s else Returns.fail "not lower case"

// In sequence: the second check does not run when the first one fails.
let inSequence = notBlank >=> short >=> lower
// In parallel: every check runs.
let inParallel = short &&& lower

printfn "%A" (inSequence "ABCDEFGH")   // Failure ["too long"]
printfn "%A" (inParallel "ABCDEFGH")   // Failure ["too long"; "not lower case"]
```

Inside the `returns { }` builder, `let!` is sequential and `and!` is parallel. A common shape is to validate the independent inputs with `and!`, then compute with `let!`:

```fsharp
open ROP

let positive name value =
    if value > 0.0 then Returns.ok value else Returns.fail (sprintf "%s must be positive" name)

let velocity flow diameter =
    returns {
        let! q = positive "flow" flow
        and! d = positive "diameter" diameter     // both inputs are always checked
        let area = System.Math.PI * d * d / 4.0
        let! v = positive "velocity" (q / area)   // runs only if the inputs are valid
        return v
    }

printfn "%A" (velocity -1.0 0.0)   // Failure ["flow must be positive"; "diameter must be positive"]
```

## 3. Warnings

A warning says "the result is usable, but you should know this": an extrapolated correlation, a value near a limit, a default that replaced a missing input. Warnings travel with the value through every combinator.

- `Returns.warn message value` creates a success with a warning.
- `Returns.warnIfLazy` adds a warning when a condition holds, and builds the message only then.
- `Returns.filterWith` turns a success into a failure when a condition does not hold.

```fsharp
open ROP

let checkVelocity v =
    Returns.ok v
    |> Returns.warnIfLazy (fun x -> x > 3.0) (fun () -> "velocity above the erosion guideline")
    |> Returns.filterWith (fun x -> x < 10.0) (fun x -> sprintf "velocity %.1f m/s is not acceptable" x)

printfn "%A" (checkVelocity 2.0)    // Success (2.0, [])
printfn "%A" (checkVelocity 4.0)    // Success (4.0, ["velocity above the erosion guideline"])
printfn "%A" (checkVelocity 12.0)   // a Failure with the error and the earlier warning
```

When the same warning is raised many times, summarise it once before showing it:

```fsharp
open ROP

let node i = Returns.warn "Reynolds below range" i

let solved = Returns.traverseList node [ 1 .. 100 ]

// One line per kind of warning, with its number of occurrences.
printfn "%A" (solved |> Returns.summariseWarnings id |> function Success (_, w) -> w | Failure _ -> [])
```

Do not call `warnIf` repeatedly on one accumulating value in a loop: each call copies all the warnings collected so far. Use `foldSteps` (next chapter).

## 4. Working with collections

| You want | Function |
| --- | --- |
| Check every item and report all the errors | `Returns.traverseList` / `traverseArray` |
| Stop at the first bad item | `Returns.traverseListFailFast` / `traverseArrayFailFast` |
| Carry a state from one item to the next | `Returns.foldSteps` |

```fsharp
open ROP

let positive i = if i > 0 then Returns.ok i else Returns.fail (sprintf "item %d is not positive" i)

printfn "%A" (Returns.traverseList positive [ 1; -2; 3; -4 ])           // both errors
printfn "%A" (Returns.traverseListFailFast positive [ 1; -2; 3; -4 ])   // the first one only

// A marching calculation: the pressure at each segment depends on the previous one.
let segment pressure drop =
    let outlet = pressure - drop
    if outlet <= 0.0 then Returns.fail "pressure exhausted"
    elif outlet < 2.0 then Returns.warn "low pressure" outlet
    else Returns.ok outlet

printfn "%A" ([ 3.0; 4.0; 2.0 ] |> Returns.foldSteps segment 10.0)   // Success (1.0, ["low pressure"])
```

## 5. Validating records

`ROP.Validation` describes the rules of a record in one place. It reports every failing rule with the property it belongs to.

```fsharp
open ROP
open ROP.Validation   // open it last: its `Ok` hides `Result.Ok`

type Pump = { Tag: string; FlowRate: float; Head: float }

let validatePump =
    createValidatorFor<Pump>() {
        validate (fun p -> p.Tag) [ isNotEmptyOrWhitespace; hasMaxLengthOf 12 ]
        validate (fun p -> p.FlowRate) [ isGreaterThan 0.0 ]
        validate (fun p -> p.Head) [ isGreaterThan 0.0 ]
    }

let pump = { Tag = ""; FlowRate = -1.0; Head = 20.0 }

// Bridge to Returns, to continue in a pipeline.
let checkedPump = validatePump pump |> toReturnsWith pump

match checkedPump with
| Success _ -> printfn "valid"
| Failure items -> for item in items do printfn "%s: %s" item.property item.message
```

When a rule needs a database or a web service, use the asynchronous builder. Checks run concurrently and the errors come back in the order you declared them. Use the `...Ct` operations so that cancellation reaches your call.

```fsharp
open System.Threading
open System.Threading.Tasks
open ROP
open ROP.Validation

type SignUp = { Name: string; Email: string }

// Stands for a remote lookup.
let isFree (email: string) (token: CancellationToken) =
    task {
        do! Task.Delay(10, token)
        return email <> "taken@example.com"
    }

let validateSignUp =
    createAsyncValidatorFor<SignUp>() {
        validate (fun s -> s.Name) [ isNotEmptyOrWhitespace ]
        validateAsyncCt (fun s -> s.Email) [ satisfiesAsyncCt "emailFree" "E-mail already used" isFree ]
    }

let state = (validateSignUp { Name = ""; Email = "taken@example.com" } CancellationToken.None).Result
printfn "%A" state   // two errors: Name, then Email
```

For a list of child records use `eachItemWithAsync`.

## 6. Calling the outside world

Exceptions are not failures: the library never catches them for you. Convert them at the boundary, once.

| Need | Function |
| --- | --- |
| Turn an exception into a `Failure` | `Returns.tryCatch`, `ReturnsTask.tryCatchWith` |
| Several calls at once, with a limit | `ReturnsTask.traverseListParallel` |
| Give the running calls a cancellation token | `ReturnsTask.traverseListParallelCancellable` |
| A time limit per call | `ReturnsTask.withTimeout` |
| Repeat a failed call | `ReturnsTask.retry` |

The functions below stack: here each attempt has a time limit, failed attempts are repeated, and at most four items are processed at once.

```fsharp
open System
open System.Collections.Concurrent
open System.Threading
open System.Threading.Tasks
open ROP

type FetchError =
    | Timeout of id: int
    | Unavailable of message: string

// Stands for a service that fails the first time it is asked for item 2.
let calls = ConcurrentDictionary<int, int>()
let fetch (id: int) (token: CancellationToken) : Task<Returns<float, FetchError>> =
    task {
        do! Task.Delay(10, token)
        let n = calls.AddOrUpdate(id, 1, fun _ previous -> previous + 1)
        if id = 2 && n = 1 then return Returns.fail (Unavailable "busy")
        else return Returns.ok (float id * 1.5)
    }

let policy =
    { MaxAttempts = 3
      BaseDelay = TimeSpan.FromMilliseconds 20.
      MaxDelay = TimeSpan.FromSeconds 1.
      Jitter = true }

// Retry only what can succeed on a second attempt.
let transient errors =
    errors |> List.forall (function Timeout _ | Unavailable _ -> true)

let attempt = ReturnsTask.withTimeout (TimeSpan.FromSeconds 2.) Timeout fetch
let resilient = ReturnsTask.retry policy transient attempt

let prices = (ReturnsTask.traverseListParallelCancellable 4 CancellationToken.None resilient [ 1; 2; 3 ]).Result
printfn "%A" prices   // Success ([1.5; 3.0; 4.5], [])
```

Remember:

- Retry only operations that are safe to repeat.
- A timeout works only if your operation passes the token to its input and output calls.
- Results come back in input order, whatever finishes first.
- The function you pass to a parallel traversal must not modify shared state without protection.

When each step needs the previous one, use `returnsTask { }`. `let!` stops at the first failure and `and!` runs both branches at once.

```fsharp
open System.Threading.Tasks
open ROP

let loadCustomer (id: int) : Task<Returns<string, string>> = Task.FromResult (Returns.ok "ACME")
let loadCredit (id: int) : Task<Returns<float, string>> = Task.FromResult (Returns.warn "credit data is a day old" 500.0)

let summary id =
    returnsTask {
        let! name = loadCustomer id
        and! credit = loadCredit id
        return sprintf "%s: %.0f" name credit
    }

printfn "%A" (summary 7).Result   // Success ("ACME: 500", ["credit data is a day old"])
```

## 7. Testing

`ROP.Testing` works with any test framework: its functions raise an exception that lists every message.

```fsharp
open ROP
open ROP.Testing

let half x =
    if x % 2 <> 0 then Returns.fail "odd"
    elif x > 100 then Returns.warn "large" (x / 2)
    else Returns.ok (x / 2)

let value = half 10 |> expectNoWarnings                 // 5
let large = half 200 |> expectWarningMatching ((=) "large")
half 3 |> expectFailureMatching ((=) "odd")

printfn "%d %d" value large   // 5 100
```

## 8. A complete example: a heat exchanger

The usual structure of a calculation: validate the inputs together, compute step by step, add engineering warnings, and format only at the end.

```fsharp
open System
open ROP

type Input =
    { Duty: float          // kW
      HotIn: float         // degC
      HotOut: float
      ColdIn: float
      ColdOut: float
      U: float }           // W/m2K

type Message =
    | NotPositive of string
    | TemperatureCross
    | SmallApproach of float

let positive name v =
    if v > 0.0 then Returns.ok v else Returns.fail (NotPositive name)

// Log mean temperature difference, counter-current flow.
let lmtd (i: Input) =
    let hotEnd = i.HotIn - i.ColdOut
    let coldEnd = i.HotOut - i.ColdIn
    if hotEnd <= 0.0 || coldEnd <= 0.0 then
        Returns.fail TemperatureCross
    else
        let mean =
            if abs (hotEnd - coldEnd) < 1e-9 then hotEnd
            else (hotEnd - coldEnd) / log (hotEnd / coldEnd)
        let approach = min hotEnd coldEnd
        Returns.ok mean
        |> Returns.warnIfLazy (fun _ -> approach < 5.0) (fun () -> SmallApproach approach)

let area (i: Input) =
    returns {
        let! duty = positive "duty" i.Duty
        and! u = positive "U" i.U                     // independent inputs: report both
        let! dt = lmtd i                              // needs valid temperatures
        return duty * 1000.0 / (u * dt)
    }

let report result =
    let describe = function
        | NotPositive name -> sprintf "%s must be positive" name
        | TemperatureCross -> "the streams cross in temperature"
        | SmallApproach a -> sprintf "approach of %.1f K: the area is very sensitive" a
    match result with
    | Success (a, warnings) ->
        printfn "area %.1f m2" a
        for w in warnings do printfn "  warning: %s" (describe w)
    | Failure errors ->
        for e in errors do printfn "  error: %s" (describe e)

let basis = { Duty = 500.0; HotIn = 120.0; HotOut = 80.0; ColdIn = 25.0; ColdOut = 60.0; U = 400.0 }

report (area basis)
report (area { basis with HotOut = 28.0 })            // small approach
report (area { basis with Duty = 0.0; U = -1.0 })     // two errors
```

A longer version is in [`Examples.Returns.HeatExchanger.fsx`](../examples/Examples.Returns.HeatExchanger.fsx).

For loops that run millions of times, do not use `Returns` inside the loop: see [Zero-allocation paths](ZERO-ALLOC.md).

## 9. Common problems

| Symptom | Cause | Remedy |
| --- | --- | --- |
| `>>=` or `&&&` does not compile ("takes too many arguments") | operators not opened | `open ROP.Returns.Operators` |
| `Ok 1` does not compile | `ROP.Validation` is open | write `Result.Ok 1` |
| `Result.fold` expects other arguments | `open ROP` brings a sequence fold with the same name | `Microsoft.FSharp.Core.Result.fold` |
| Only the first error is reported | sequential composition used for independent checks | `&&&` or `and!` |
| Warnings disappeared | `toPlainResult`, `toOption` or `defaultValue` drop them | read them first |
| A loop with warnings becomes very slow | `warnIf` re-applied to one value | `foldSteps` |
| An exception escapes a pipeline | exceptions are not failures | `tryCatch` at the boundary |
| `Validation` or parallel results differ between runs | your function changes shared state | keep it pure |

More cases are listed under [Pitfalls](../README.md#7-pitfalls).
