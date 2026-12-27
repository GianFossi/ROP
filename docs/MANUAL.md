# Ganfoss.ROP user manual

This manual is for F# developers who want to use Ganfoss.ROP in an application. It follows the problems you meet, in the order you usually meet them. > **Read the [README](../README.md) as well.** This manual does not repeat it: installation, core concepts, design principles, the full list of pitfalls, performance, building and publishing are described only there.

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
9. [Name conflicts with FSharp.Core 8 and later](#9-name-conflicts-with-fsharpcore-8-and-later)
10. [Function reference](#10-function-reference)

## 1. First steps

Install the package as described in [Installation](../README.md#1-installation). The additions to `Result`, `Choice` and `Option` are then available without any `open`; `Returns` and the builders need `open ROP`.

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

In a loop that threads a state from one item to the next, use `foldSteps` (next chapter) rather than re-assigning one accumulating value.

Two costs to know about when warnings pile up:

- **Do not match `Success`/`Failure` at every step of a loop that accumulates warnings.** The match builds the list of warnings each time, so the cost grows with the square of the steps (4,000 steps allocate 256 MB). Match `Succeeded`/`Failed`, which build nothing, or test `Returns.hasWarnings`.
- **A recursion that warns at every level is safe.** The next step is not a tail call when there are warnings to keep, so the recursion nests; since 3.0.1, when the stack runs short, `bind` continues on a fresh one. A million levels work. A very deep recursion is still clearer, and faster, as a loop.

```fsharp
open ROP

// A warning at every level: the recursion nests, one million deep.
let rec descend level : Returns<int, string> =
    if level = 0 then Returns.ok 0
    else Returns.warn "level passed" level |> Returns.bind (fun _ -> descend (level - 1))

match descend 1_000_000 with
| Succeeded (_, warnings) -> printfn "%d warnings kept" warnings.Count
| Failed _ -> printfn "unexpected failure"
```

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

### The same on a plain `Result`

When no warnings are needed, the `Result` and `Option` additions work without any `open`:

```fsharp
let parse (text: string) =
    match System.Int32.TryParse text with
    | true, n -> Ok n
    | _ -> Error $"'{text}' is not a number"

// Stop at the first bad item, or report them all.
printfn "%A" (Result.traverseList parse [ "1"; "x"; "y" ])
printfn "%A" (Result.traverseListAll parse [ "1"; "x"; "y" ])

// A condition on the value, and a string that may be blank.
printfn "%A" (parse "-3" |> Result.require (fun n -> n > 0) "must be positive")
printfn "%A" (Option.ofString "   ")
```

## 5. Validating records

`ROP.Validation` describes the rules of a record in one place. It reports every failing rule with the property it belongs to.

```fsharp
open ROP
open ROP.Validation

type Pump = { Tag: string; FlowRate: float; Head: float }

let validatePump =
    createValidatorFor<Pump>() {
        validate (fun p -> p.Tag) [ isNotEmptyOrWhitespace; hasMaxLengthOf 12 ]
        validate (fun p -> p.FlowRate) [ isGreaterThan 0.0 ]
        validate (fun p -> p.Head) [ isGreaterThan 0.0 ]
    }

let pump = { Tag = ""; FlowRate = -1.0; Head = 20.0 }

// A validator returns Returns: keep the record to continue in a pipeline.
let checkedPump = validatePump pump |> Returns.map (fun () -> pump)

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

In code that is only warm, note that `Success` and `Failure` are patterns that build the message list: on a result returned by a function the compiler does not inline, a match allocates about 56 B. Matching the cases `Succeeded (value, warnings)` and `Failed (first, rest)` allocates nothing.

## 9. Name conflicts with FSharp.Core 8 and later

The library adds to the FSharp.Core modules `Result` and `Option` (and defines a `Choice` module) as soon as the package is referenced, because `ROP.Extensions` is opened automatically. One name needs attention, checked against FSharp.Core 8.0.100, 9.0.201, 10.0.100 and 11.0.101.

| Name | When | What you get | What to do |
| --- | --- | --- | --- |
| `Failure` | without `open ROP` | FSharp.Core's function that builds an exception | `open ROP` where you build or match a `Returns` |

All functions of FSharp.Core's `Result` and `Option` are the standard ones.

ROP used to duplicate some of them. The copies were removed; your calls do not change and resolve to FSharp.Core:

| Removed from ROP | In FSharp.Core since |
| --- | --- |
| `Result.mapError` | 4.1.0 |
| `Result.isOk`, `isError`, `defaultValue`, `defaultWith`, `toOption` | 6.0.6 |

`Result.fold` is also FSharp.Core's: ROP's fold over a sequence of results is now called `Result.foldSeq`.

An assembly compiled against an earlier package must be recompiled.

```fsharp
let one : Result<int, string> = Ok 1

// ROP's addition: accumulate over a sequence of results.
let total = [ Ok 1; Ok 2 ] |> Result.foldSeq (+) (Ok 0 : Result<int, string>)
// FSharp.Core's fold: apply the folder to the value of one result.
let single = Result.fold (fun state x -> state + x) 10 one

printfn "%A %d" total single   // Ok 3 11
```

For other frequent mistakes see [Pitfalls](../README.md#7-pitfalls).

## 10. Function reference

Every public function and builder operation, generated from the code by [`GenerateReference.fsx`](GenerateReference.fsx). CI fails if this chapter is out of date. The README has a [shorter guide by topic](../README.md#5-api-reference).

- **Signature** has one line per parameter, in the order you pass them; the line starting with `->` is the result type. `System` namespaces are omitted.
- **Input** and **Output** say what each parameter and the result mean.
- In validation operations the first input, `config`, is supplied by the builder: you write only the following ones.
- The plumbing of the `returns { }` and `returnsTask { }` builders (`Bind`, `Return`, ...) is not listed.

<!-- reference:begin (generated by GenerateReference.fsx, do not edit) -->

### `Option`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `apply` | `f: ('T -> 'U) option`<br>`x: 'T option`<br>`-> 'U option` | `f`: The option function.<br>`x`: The option value. | An option of the function applied to the value, or `None` if either the function or the value is `None`. | Applies an option value to an option function. |
| `unzip` | `v: ('T * 'U) option`<br>`-> 'T option * 'U option` | `v`: The value. | The resulting tuple. | If value is Some, returns both of them tupled. Otherwise it returns None tupled. |
| `zip` | `x: 'T option`<br>`y: 'U option`<br>`-> ('T * 'U) option` | `x`: The first value.<br>`y`: The second value. | The resulting option. | If both value are Some, returns both of them tupled. Otherwise it returns None. |
| `zip3` | `x: 'T option`<br>`y: 'U option`<br>`z: 'V option`<br>`-> ('T * 'U * 'V) option` | `x`: The first value.<br>`y`: The second value.<br>`z`: The third value. | The resulting option. | If all 3 values are Some, returns them tupled. Otherwise it returns None. |
| `toResult` | `source: 'T option`<br>`-> Result<'T,unit>` | `source`: The option value. | The resulting Result value. | Converts an option to a Result. |
| `toResultWith` | `errorValue: 'Error`<br>`source: 'T option`<br>`-> Result<'T,'Error>` | `errorValue`: The error value to be used in case of None.<br>`source`: The option value. | The resulting Result value. | Converts an option to a Result. |
| `ofResult` | `source: Result<'T,'Error>`<br>`-> 'T option` | `source`: The Result value. | The resulting option value. | Converts a Result to an option. |
| `protect` | `f: ('T -> 'U)`<br>`x: 'T`<br>`-> 'U option` | `f`: The function to protect (that may raise an exception).<br>`x`: The argument to apply `f` to. | `Some` of the function's result, or `None` if it threw (the exception itself is discarded). | Creates a safe version of the supplied function, which returns an option&lt;'U&gt; instead of throwing exceptions. |
| `ofPair` | `pair: bool * 'T`<br>`-> 'T option` | `pair`: Pair of bool and value. | `Some` if bool is `true`, `None` otherwise. | Converts pair of bool and value to Option. |
| `either` | `fSome: ('a -> 'b)`<br>`fNone: (unit -> 'b)`<br>`source: 'a option`<br>`-> 'b` | `fSome`: Function to be applied to source, if it contains a Some value.<br>`fNone`: Function to be invoked, if the source is None.<br>`source`: The source value, containing a Some or a None. | The result of applying either function. | Extracts a value from either side of an Option, for parity with `Returns.either`/`Result.either`/`Choice.either`. |
| `ignore` | `source: 'T option`<br>`-> unit option` | `source`: The option value. | `Some ()` if the option is `Some`, `None` otherwise. | Ignores the value inside the option, if any. |
| `traverseList` | `mapping: ('T -> 'U option)`<br>`items: 'T list`<br>`-> 'U list option` | `mapping`: The function applied to each item.<br>`items`: The input items. | `Some` with the values in input order, or `None`. | Applies a function returning an option to every item; the result is `Some` only if every item gives `Some`. Stops at the first `None`. |
| `sequenceList` | `sources: 'T option list`<br>`-> 'T list option` | `sources`: The options to combine. | `Some` with the values in input order if all are `Some`, otherwise `None`. | Turns a list of options into an option of the list. |
| `ofString` | `value: string`<br>`-> string option` | `value`: The string, possibly `null`. | `None` for `null`, empty or white-space strings; otherwise `Some value`, unchanged. | Turns a string with no content into `None`. |

### `Choice`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `result` | `x: 'a`<br>`-> Choice<'a,'b>` | `x`: The value to wrap. | `Choice1Of2 x`. | Creates a Choice1Of2 ("success") with the supplied value. |
| `throw` | `x: 'a`<br>`-> Choice<'b,'a>` | `x`: The value to wrap. | `Choice2Of2 x`. | Creates a Choice2Of2 ("failure") with the supplied value. |
| `apply` | `f: Choice<('T -> 'U),'Error>`<br>`x: Choice<'T,'Error>`<br>`-> Choice<'U,'Error>` | `f`: The function wrapped in a Choice1Of2 or a Choice2Of2.<br>`x`: The value wrapped in a Choice1Of2 or a Choice2Of2. | A Choice1Of2 of the function applied to the value, or the first `Choice2Of2` if either the function or the value is `Choice2Of2`. | Applies the wrapped value to the wrapped function when both are Choice1Of2 and returns a wrapped result or the first Choice2Of2. This is as if Choice1Of2 respresents a Success value and Choice2Of2 a Failure. |
| `map` | `mapping: ('T -> 'U)`<br>`source: Choice<'T,'T2>`<br>`-> Choice<'U,'T2>` | `mapping`: A function to apply to the Choice1Of2 value.<br>`source`: The source input value. | A Choice1Of2 of the input value after applying the mapping function, or the original Choice2Of2 value if the input is Choice2Of2. | Maps the value on the Choice1Of2 if any. |
| `map2` | `f: ('T -> 'U -> 'V)`<br>`x: Choice<'T,'Error>`<br>`y: Choice<'U,'Error>`<br>`-> Choice<'V,'Error>` | `f`: The function used to function to combine the Choice1Of2 values.<br>`x`: The first Choice value.<br>`y`: The second Choice value. | The combined value, or the first Choice2Of2. | Creates a Choice value from a pair of Choice values, using a function to combine the Choice1Of2 values. |
| `map3` | `f: ('T -> 'U -> 'V -> 'W)`<br>`x: Choice<'T,'Error>`<br>`y: Choice<'U,'Error>`<br>`z: Choice<'V,'Error>`<br>`-> Choice<'W,'Error>` | `f`: The function used to combine the three Choice1Of2 values.<br>`x`: The first Choice value.<br>`y`: The second Choice value.<br>`z`: The third Choice value. | The combined value, or the first Choice2Of2 encountered (x, then y, then z). | Creates a Choice value from three Choice values, using a function to combine the Choice1Of2 values. |
| `apply2With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`f: ('T -> 'U -> 'V)`<br>`x: Choice<'T,'Error>`<br>`y: Choice<'U,'Error>`<br>`-> Choice<'V,'Error>` | `combiner`: Combines two Choice2Of2 values into one, when both sides fail.<br>`f`: The function to apply to both Choice1Of2 values when both sides succeed.<br>`x`: The first input Choice.<br>`y`: The second input Choice. | A Choice1Of2 of the combined value, the single Choice2Of2 when only one side failed, or the combined Choice2Of2 when both failed. | Like `apply`, but when BOTH sides are a Choice2Of2, combines them with `combiner` instead of only keeping the first one. Useful to accumulate failures (e.g. with a list-typed 'Error and `combiner = (@)`) without switching to the `Returns` type. |
| `apply3With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`f: ('T -> 'U -> 'V -> 'W)`<br>`x: Choice<'T,'Error>`<br>`y: Choice<'U,'Error>`<br>`z: Choice<'V,'Error>`<br>`-> Choice<'W,'Error>` | `combiner`: Combines two Choice2Of2 values into one; applied pairwise when two or more sides fail.<br>`f`: The function to apply to all three Choice1Of2 values when every side succeeds.<br>`x`: The first input Choice.<br>`y`: The second input Choice.<br>`z`: The third input Choice. | A Choice1Of2 of the combined value, the single Choice2Of2 when only one side failed, or the combined Choice2Of2 when two or more failed. | Three-argument version of `apply2With`, combining every Choice2Of2 encountered via `combiner`. |
| `flatten` | `source: Choice<Choice<'T1,'T2>,'T2>`<br>`-> Choice<'T1,'T2>` | `source`: The nested Choice. | A single Choice1Of2 of the value when it was nested with Choice1Of2s, or the Choice2Of2. | Flattens two nested Choice. |
| `bind` | `binder: ('T -> Choice<'U,'T2>)`<br>`source: Choice<'T,'T2>`<br>`-> Choice<'U,'T2>` | `binder`: A function that takes the value of type T and transforms it into a Choice containing (potentially) a value of type U.<br>`source`: The source input value. | A result of the output type of the binder. | If the input value is a Choice2Of2 leaves it unchanged, otherwise maps the value on the Choice1Of2 and flattens the resulting nested Choice. |
| `catch` | `f: ('t -> Choice<'v,'e>)`<br>`source: Choice<'v,'t>`<br>`-> Choice<'v,'e>` | `f`: The function applied to a Choice2Of2 value, producing a new Choice.<br>`source`: The input choice. | The input unchanged when it is a Choice1Of2; otherwise the Choice produced by `f`. | Obsolete alias kept for backward compatibility; use `bindChoice2Of2` instead. |
| `bindChoice2Of2` | `binder: ('T2 -> Choice<'T,'U2>)`<br>`source: Choice<'T,'T2>`<br>`-> Choice<'T,'U2>` | `binder`: A function that takes the value of type T and transforms it into a Choice containing (potentially) a value of type U.<br>`source`: The source input value. | A result of the output type of the binder. | If the input value is a Choice1Of2 leaves it unchanged, otherwise maps the value on the Choice2Of2 and flattens the resulting nested Choice. |
| `either` | `fChoice1Of2: ('a -> 'b)`<br>`fChoice2Of2: ('c -> 'b)`<br>`source: Choice<'a,'c>`<br>`-> 'b` | `fChoice1Of2`: Function to be applied to source, if it contains a Choice1Of2 value.<br>`fChoice2Of2`: Function to be applied to source, if it contains a Choice2Of2 value.<br>`source`: The source value, containing a Choice1Of2 or a Choice2Of2. | The result of applying either functions. | Extracts a value from either side of a Choice. |
| `protect` | `f: ('T -> 'U)`<br>`x: 'T`<br>`-> Choice<'U,exn>` | `f`: The function to protect (that may raise an exception).<br>`x`: The argument to apply `f` to. | A Choice1Of2 of the function's result, or a Choice2Of2 carrying the caught exception. | Creates a safe version of the supplied function, which returns a Choice&lt;'U,exn&gt; instead of throwing exceptions. |

### `Result`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `valueOrFailwith` | `source: Result<'T,'Error>`<br>`-> 'T` | `source`: The input `Returns` (result) type. | The Ok value. | Takes a `Result` container and extract its Value in case of Success. Otherwise, raise/throw an exception with the list of Failure Messages associated to the Failure status. |
| `tryCatch` | `f: ('T -> 'U)`<br>`value: 'T`<br>`-> Result<'U,exn>` | `f`: The supplied function (that may fail raising an exceptions).<br>`value`: The argument value of the supplied function. | An Ok of the function's result, or an Error carrying the caught exception. | Creates a safe version of the supplied function, which returns a Result instead of throwing exceptions. |
| `protect` | `f: ('T -> 'U)`<br>`value: 'T`<br>`-> Result<'U,exn>` | `f`: The supplied function (that may fail raising an exceptions).<br>`value`: The argument value of the supplied function. | An Ok of the function's result, or an Error carrying the caught exception. | Creates a safe version of the supplied function, which returns a Result instead of throwing exceptions. |
| `(\|Pass\|Fail\|)` | `source: Result<'T,'Error>`<br>`-> Choice<'T,'Error>` | `source`: The input `Result` type. | `Pass value` for Ok; `Fail msgs` for Error. | Takes a `Result` container container and transfor it into an Active Pattern result (\|Pass\|Fail\|). |
| `ofOption` | `errorMessage: 'Error`<br>`option: Option<'T>`<br>`-> Result<'T,'Error>` | `errorMessage`: The error to use when the option is `None`.<br>`option`: The input option type. | An Ok of the option's value when `Some`; otherwise an Error carrying `errorMessage`. | Creates a `Result` container from a Option. |
| `toChoice` | `source: Result<'T,'Error>`<br>`-> Choice<'T,'Error>` | `source`: The input `Result` type. | `Choice1Of2 value` for Ok; `Choice2Of2 error` for Error. | Converts a `Result` container into a Choice container. |
| `ofChoice` | `source: Choice<'T,'Error>`<br>`-> Result<'T,'Error>` | `source`: The input choice type: Choice1Of2 for Ok, Choice2Of2 for Error. | An Ok wrapping the Choice1Of2 value, or an Error wrapping the Choice2Of2 value. | Creates a `Result` container from a Choice. |
| `either` | `fOk: ('T -> 'a)`<br>`fError: ('Error -> 'a)`<br>`source: Result<'T,'Error>`<br>`-> 'a` | `fOk`: Function to be applied to source, if it contains an Ok value.<br>`fError`: Function to be applied to source, if it contains an Error value.<br>`source`: The input `Result` type. | The result of applying either functions. | Takes an input `Result` container, and: if it is a Ok, maps its Ok Value with the given "fOk" function; if it is a Error, maps it Error Messages with the given "fError" function. |
| `apply` | `wrappedOkFunction: Result<('T -> 'U),'Error>`<br>`source: Result<'T,'Error>`<br>`-> Result<'U,'Error>` | `wrappedOkFunction`: The function wrapped in an Ok or an Error.<br>`source`: The input `Result` type. | An Ok of the function applied to the value, or the first `Error` if either the function or the value is `Error`. | Takes a given function ( 'T -&gt; 'U ) [already wrapped inside a Ok or Error `Result` container] and an input `Result` container, then: if both the `Result` containers are a Ok, maps the given Ok Value, with the given "okFunction" function otherwise the existing error messages of one of the two function and input `Result` containers container is propagated. |
| `bimap` | `errorMapper: ('Error1 -> 'Error2)`<br>`okMapper: ('T1 -> 'T2)`<br>`source: Result<'T1,'Error1>`<br>`-> Result<'T2,'Error2>` | `errorMapper`: Function applied to the Error value.<br>`okMapper`: Function applied to the Ok value.<br>`source`: The input `Result` type. | The same case (Ok/Error), with its payload transformed by the matching mapper. | Maps both sides of a `Result` in a single call: the Ok value with `okMapper`, or the Error value with `errorMapper`. |
| `bindError` | `binder: ('Error1 -> Result<'T,'Error2>)`<br>`source: Result<'T,'Error1>`<br>`-> Result<'T,'Error2>` | `binder`: A function that takes the error and transforms it into a new Result (possibly recovering into an Ok).<br>`source`: The source input value. | The original Ok, or the result of applying `binder` to the error. | If the input is Ok, leaves it unchanged; otherwise maps the Error value through `binder`, which may itself turn the failure back into an Ok (e.g. a fallback/retry/recovery value). This is the Error-side counterpart of `Result.bind` (which only ever chains on the Ok side). |
| `catch` | `source: Result<'T,'Error1>`<br>`f: ('Error1 -> Result<'T,'Error2>)`<br>`-> Result<'T,'Error2>` | `source`: The source input value.<br>`f`: A function that takes the error and transforms it into a new Result (possibly recovering into an Ok). | The original Ok, or the result of applying `f` to the error. | Like `bindError` but with flipped arguments, convenient for piping: `source \|> Result.catch recover`. |
| `map2` | `f: ('T1 -> 'T2 -> 'T3)`<br>`x: Result<'T1,'Error>`<br>`y: Result<'T2,'Error>`<br>`-> Result<'T3,'Error>` | `f`: The function used to combine the content of the Successful values of the given input.<br>`x`: The first Result value.<br>`y`: The second Result value. | The combined value, or the first Error. | Creates a Result value from a pair of Result values, using a function to combine all of them. That is: `apply (apply (Ok f) x) y)` |
| `map3` | `f: ('T -> 'U -> 'U -> 'V)`<br>`x: Result<'T,'Error>`<br>`y: Result<'U,'Error>`<br>`z: Result<'U,'Error>`<br>`-> Result<'V,'Error>` | `f`: The function used to combine the content of the Successful values of the given input.<br>`x`: The first Result value.<br>`y`: The second Result value.<br>`z`: The Third Result value. | The combined value, or the first Error. | Creates a Result value from 3 Result values, using a function to combine all of them. That is: `apply (apply (apply (Ok f) x) y) z)` |
| `map4` | `okFunction: ('T -> 'U -> 'V -> 'W -> 'Z)`<br>`source1: Result<'T,'Error>`<br>`source2: Result<'U,'Error>`<br>`source3: Result<'V,'Error>`<br>`source4: Result<'W,'Error>`<br>`-> Result<'Z,'Error>` | `okFunction`: The function used to combine the content of the Successful values of the given inputs.<br>`source1`: The first Result value.<br>`source2`: The second Result value.<br>`source3`: The third Result value.<br>`source4`: The fourth Result value. | The combined value, or the first Error. | Creates a Result value from 4 Result values, using a function to combine all of them. That is: `apply (apply (apply (apply (map okFunction source1) source2) source3) source4)` |
| `apply2With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`mapper: ('T1 -> 'T2 -> 'U)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`-> Result<'U,'Error>` | `combiner`: Combines two Error values into one, when both sides fail.<br>`mapper`: The function to apply to both Ok values when both sides succeed.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`. | An Ok of the combined value, the single Error when only one side failed, or the combined Error when both failed. | Like `apply`, but when BOTH sides are an Error, combines them with `combiner` instead of only keeping the first one. Useful to accumulate errors on a plain `Result<'T,'Error>` (e.g. with `'Error = 'Msg list` and `combiner = (@)`) without switching to the `Returns` type. |
| `apply3With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`mapper: ('T1 -> 'T2 -> 'T3 -> 'U)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`source3: Result<'T3,'Error>`<br>`-> Result<'U,'Error>` | `combiner`: Combines two Error values into one; applied pairwise, left-to-right, when two or more sides fail.<br>`mapper`: The function to apply to all three Ok values when every side succeeds.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`.<br>`source3`: The third input `Result`. | An Ok of the combined value, the single Error when only one side failed, or the combined Errors when two or more failed. | Three-argument version of `apply2With`, combining every Error encountered (in left-to-right order) via `combiner`. |
| `map2With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`mapper: ('T1 -> 'T2 -> 'U)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`-> Result<'U,'Error>` | `combiner`: Combines two Error values into one, when both sides fail.<br>`mapper`: The function to apply to both Ok values when both sides succeed.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`. | An Ok of the combined value, the single Error when only one side failed, or the combined Error when both failed. | Alias of `apply2With` under the "map" naming used by `map2`; same accumulating behavior. |
| `map3With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`mapper: ('T1 -> 'T2 -> 'T3 -> 'U)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`source3: Result<'T3,'Error>`<br>`-> Result<'U,'Error>` | `combiner`: Combines two Error values into one; applied pairwise when two or more sides fail.<br>`mapper`: The function to apply to all three Ok values when every side succeeds.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`.<br>`source3`: The third input `Result`. | An Ok of the combined value, the single Error when only one side failed, or the combined Errors when two or more failed. | Alias of `apply3With` under the "map" naming used by `map3`; same accumulating behavior. |
| `zipWith` | `combiner: ('Error -> 'Error -> 'Error)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`-> Result<('T1 * 'T2),'Error>` | `combiner`: Combines two Error values into one, when both sides fail.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`. | An Ok of the tupled values, the single Error when only one side failed, or the combined Error when both failed. | Like `zip` (defined further below), but combines both Errors via `combiner` instead of only keeping the first one. |
| `zip3With` | `combiner: ('Error -> 'Error -> 'Error)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`source3: Result<'T3,'Error>`<br>`-> Result<('T1 * 'T2 * 'T3),'Error>` | `combiner`: Combines two Error values into one; applied pairwise when two or more sides fail.<br>`source1`: The first input `Result`.<br>`source2`: The second input `Result`.<br>`source3`: The third input `Result`. | An Ok of the tupled values, the single Error when only one side failed, or the combined Errors when two or more failed. | Three-argument version of `zipWith`. |
| `flatten` | `source: Result<Result<'T,'Error>,'Error>`<br>`-> Result<'T,'Error>` | `source`: The nested Results. | A single Ok of the value when it was nested with OKs, or the Error. | Flattens two nested Results. |
| `merge` | `addSuccess: ('T1 -> 'T2 -> 'T3)`<br>`addFailure: ('Error -> 'Error -> 'Error)`<br>`source1: Result<'T1,'Error>`<br>`source2: Result<'T2,'Error>`<br>`-> Result<'T3,'Error>` | `addSuccess`: The given function that define the mergin operation on success values.<br>`addFailure`: The given function that define the mergin operation on erro messages.<br>`source1`: The first input `Result` type.<br>`source2`: The second input `Result` type. | The merged Ok, the merged Error, or whichever single Error applies. | Takes two input `Result` container, then: If both the `Result` containers are a Ok, apply the given merging function on the Ok Value of the two inputs. If both the `Result` containers are a Error, apply the given merging function on the Error Value of the two inputs. Otherwise the existing error messages of one of the two function and input `Returns` (result) container are propagated. |
| `foldSeq` | `folder: ('State -> 'T -> 'State)`<br>`state: Result<'State,'Error>`<br>`sources: Result<'T,'Error> seq`<br>`-> Result<'State,'Error>` | `folder`: Combines the running Ok state with each element's Ok value.<br>`state`: The initial (seed) `Result` value the fold starts from.<br>`sources`: The sequence of `Result` values to fold over. | The final accumulated Ok, or the first Error encountered. | Folds a sequence of `Result` values into a single running `Result`, combining Ok values with `folder` and short-circuiting (keeping only the FIRST error encountered, subsequent errors are discarded) on the first Error. |
| `foldList` | `folder: ('State -> 'T -> 'State)`<br>`state: Result<'State,'Error list>`<br>`sources: Result<'T,'Error list> seq`<br>`-> Result<'State,'Error list>` | `folder`: Combines the running Ok state with each element's Ok value.<br>`state`: The initial (seed) `Result` value the fold starts from.<br>`sources`: The sequence of `Result` values (with list-typed errors) to fold over. | The final accumulated Ok, or an Error with every error list concatenated, in order. | Variant of fold for Result with list-typed errors that accumulates all errors across failures, rather than keeping only the first error encountered. |
| `eitherTee` | `fOk: ('T -> unit)`<br>`fError: ('Error -> unit)`<br>`source: Result<'T,'Error>`<br>`-> Result<'T,'Error>` | `fOk`: Side-effecting function invoked with the value on Ok.<br>`fError`: Side-effecting function invoked with the error on Error.<br>`source`: The input `Result` type. | The original `source`, unchanged. | Takes an input `Result` container, and: if it is a Ok, it executes the given Ok function ('T -&gt; unit) on the Ok Value. if it is a Error, it executes the given Error function ('Error -&gt; unit) on the error messages. NOTE: the input `Returns` (result) containe is propagated unchanged. |
| `successTee` | `fOk: ('T -> unit)`<br>`source: Result<'T,'Error>`<br>`-> Result<'T,'Error>` | `fOk`: Side-effecting function invoked with the value on Ok; ignored on Error.<br>`source`: The input `Result` type. | The original `source`, unchanged. | Takes an input `Result` container and executes the given ok function on the (Success) Value and on its warning messages only. NOTE: the input `Result` container is propagated unchanged. |
| `failureTee` | `fError: ('Error -> unit)`<br>`source: Result<'T,'Error>`<br>`-> Result<'T,'Error>` | `fError`: Side-effecting function invoked with the error on Error; ignored on Ok.<br>`source`: The input `Result` type. | The original `source`, unchanged. | Takes an input `Returns` (result) container and executes the given Failure function on the Error Messages only. NOTE: the input `Returns` (result) container is propagated unchanged. |
| `log` | `logger: (string -> unit)`<br>`record: bool`<br>`message: string`<br>`source: Result<'T,'Error>`<br>`-> Result<'T,'Error>` | `logger`: The sink that receives the formatted log line (e.g. `Console.WriteLine`, a logging framework call, etc.).<br>`record`: Whether the log action should actually run (TRUE) or be skipped entirely (FALSE).<br>`message`: A description message prefixed to the log line.<br>`source`: The input `Result` type. | The original `source`, unchanged (logging is a side effect only). | Logs the current status of a `Result` container (its Ok value, or its Error), then propagates it unchanged. Logging can be toggled off via `record` without changing the call site. |
| `compose` | `switchFunction1: ('T -> Result<'U,'Message>)`<br>`switchFunction2: ('U -> Result<'V,'Message>)`<br>`value: 'T`<br>`-> Result<'V,'Message>` | `switchFunction1`: The first switch function to run.<br>`switchFunction2`: The second switch function to run, only if the first one succeeded.<br>`value`: The input value fed into `switchFunction1`. | The result of running both switch functions in sequence, short-circuiting on the first Error. | Compose two given (SWITCH) functions in series (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Result` container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. Note: the infix operator version is: "&gt;=&gt;". |
| `tee` | `successFunction: ('T -> 'a)`<br>`value: 'T`<br>`-> 'T` | `successFunction`: The side-effecting function to run against `value`; its result is discarded.<br>`value`: The value to pass through unchanged. | `value`, unchanged. | Applies the given "dead-end function" to a "value" and return the input "value" ignoring the results of the given function. ("&gt;=&gt; toSwitchFunction" is exactly the same as "&gt;&gt; map"). |
| `partition` | `source: Result<'T,'Error> list`<br>`-> 'T list * 'Error list` | `source`: The list of `Result` values to partition. | A tuple with both resulting lists, Oks are in the first list. | Creates two lists by classifying the values depending on whether they were wrapped with Ok or Error. |
| `zip` | `x1: Result<'a,'b>`<br>`x2: Result<'c,'b>`<br>`-> Result<('a * 'c),'b>` | `x1`: The first `Result` value.<br>`x2`: The second `Result` value. | An Ok of the tupled values if both succeeded; otherwise the first Error encountered (x1 takes priority over x2). | Takes two results and returns a tuple of the pair |
| `zip3` | `x1: Result<'a,'b>`<br>`x2: Result<'c,'b>`<br>`x3: Result<'d,'b>`<br>`-> Result<('a * 'c * 'd),'b>` | `x1`: The first `Result` value.<br>`x2`: The second `Result` value.<br>`x3`: The third `Result` value. | An Ok of the tupled values if all three succeeded; otherwise the first Error encountered, in x1/x2/x3 priority order. | Takes three results and returns a tuple of the triple. |
| `unzip` | `source: Result<('T1 * 'T2),'Error>`<br>`-> Result<'T1,'Error> * Result<'T2,'Error>` | `source`: A Result wrapping a tuple. | A tuple of two Results: both Ok (one per component) if the source was Ok, or the same Error duplicated into both positions if the source was an Error. | The inverse of `zip`: splits a Result of a pair into a pair of Results. |
| `unzip3` | `source: Result<('T1 * 'T2 * 'T3),'Error>`<br>`-> Result<'T1,'Error> * Result<'T2,'Error> * Result<'T3,'Error>` | `source`: A Result wrapping a 3-tuple. | A 3-tuple of Results: all Ok (one per component) if the source was Ok, or the same Error duplicated into all three positions if the source was an Error. | Three-argument version of `unzip`. |
| `ignore` | `source: Result<'T,'Error>`<br>`-> Result<unit,'Error>` | `source`: The Result whose value should be discarded. | `Ok ()` if `source` is Ok; otherwise the original Error. | Discards the Ok value, keeping only whether the Result succeeded or its error. |
| `traverseList` | `mapping: ('T -> Result<'U,'Error>)`<br>`items: 'T list`<br>`-> Result<'U list,'Error>` | `mapping`: The function applied to each item.<br>`items`: The input items. | Ok with the values in input order, or the first Error. | Applies a function returning a `Result` to every item and collects the values, stopping at the first Error: the following items are not evaluated. |
| `sequenceList` | `sources: Result<'T,'Error> list`<br>`-> Result<'T list,'Error>` | `sources`: The results to combine. | Ok with the values in input order, or the first Error. | Turns a list of results into a result of the list; the first Error wins. |
| `traverseListAll` | `mapping: ('T -> Result<'U,'Error>)`<br>`items: 'T list`<br>`-> Result<'U list,'Error list>` | `mapping`: The function applied to each item.<br>`items`: The input items. | Ok with the values in input order, or Error with every error in input order. | Applies a function returning a `Result` to every item and reports all the errors: every item is evaluated, even after a failure. |
| `require` | `predicate: ('T -> bool)`<br>`error: 'Error`<br>`source: Result<'T,'Error>`<br>`-> Result<'T,'Error>` | `predicate`: The condition the Ok value must satisfy.<br>`error`: The error used when the condition is false.<br>`source`: The input result. | The input when it is an Error or satisfies the condition; otherwise `Error error`. | Turns an Ok whose value does not satisfy a condition into an Error. |

### `Result.Operators`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `(>>=)` | `source: Result<'T,'Error>`<br>`successFunction: ('T -> Result<'a,'Error>)`<br>`-> Result<'a,'Error>` | `source`: The input `Result` container.<br>`successFunction`: The switch function to bind with. | The result of `Result.bind successFunction source`. | Applies the given (SWITCH) function to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing errors of the input container are propagated. The given (SWITCH) function must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this bind does not accumulate errors. Note: this is the infix operator version of "Results.bind". |
| `(>=>)` | `switchFunction1: ('a -> Result<'b,'c>)`<br>`switchFunction2: ('b -> Result<'d,'c>)`<br>`-> ('a -> Result<'d,'c>)` | `switchFunction1`: The first switch function to run.<br>`switchFunction2`: The second switch function to run, only if the first one succeeded. | A single function equivalent to running `switchFunction1` then `switchFunction2` in sequence. | This is the infix operator version of "Results.compose". Compose two given (SWITCH) functions in series (RIGHT COMPOSITION) (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. |
| `(<=<)` | `successFunction2: ('a -> Result<'b,'c>)`<br>`successFunction1: ('d -> Result<'a,'c>)`<br>`-> ('d -> Result<'b,'c>)` | `successFunction2`: The second (right-hand) switch function, applied last.<br>`successFunction1`: The first (left-hand) switch function, applied first. | A single function equivalent to running `successFunction1` then `successFunction2` in sequence. | This is the infix operator version of "Results.compose". Compose two given (SWITCH) functions in series (LEFT COMPOSITION) (i.e.: bind successFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. |
| `(<!>)` | `successFunction: ('a -> 'b)`<br>`-> (Result<'a,'c> -> Result<'b,'c>)` | `successFunction`: The plain function to lift and map with. | A function `Result<'a,'c> -> Result<'b,'c>` equivalent to `Result.map successFunction`. | This is the infix operator version of "Results.lift". Applies the given function, lifted/wrapped inside a a Success results (return) container, to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing error of the input container is propagated. |
| `(<*>)` | `wrappedSuccessFunction: Result<('a`<br>`-> 'b),'c>`<br>`-> (Result<'a,'c> -> Result<'b,'c>)` | `wrappedSuccessFunction`: The function already wrapped in a `Result` container. | A function `Result<'a,'c> -> Result<'b,'c>` equivalent to `Result.apply wrappedSuccessFunction`. | This is the infix operator version of "Results.apply". Applies the given function, already wrapped inside a Success or Failure results (return) container, to the Success Value of the given input `Returns` (result) container, if both the containers are in a Succeeded status, otherwise the existing error of either the two (input and function) containers is propagated. |

### `Computation expressions`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `result` | `ResultlBuilder` | none | The builder instance behind `result { }`. | Wraps computations in an error handling computation expression. |
| `returns` | `ReturnsBuilder` | none | The builder instance behind `returns { }`. | Wraps computations in an error handling computation expression. |
| `returnsTask` | `ReturnsTaskBuilder` | none | The builder instance behind `returnsTask { }`. | The asynchronous counterpart of `returns { }`. |

### `Check`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `isNotNull` | `error: 'a`<br>`value: 'b`<br>`-> Result<'b,'a> when 'b: null` | `error`: The error to return when `value` is null.<br>`value`: The value to check. | An Ok of the (now known non-null) value, or `error`. | Converts a nullable value into a Result, using the given error if null. |
| `isTrue` | `error: 'a`<br>`value: bool`<br>`-> Result<unit,'a>` | `error`: The error to return when `value` is false.<br>`value`: The boolean condition to check. | `Ok ()` if `value` is true; otherwise `error`. | Returns the specified error if the value is false. |
| `isFalse` | `error: 'a`<br>`value: bool`<br>`-> Result<unit,'a>` | `error`: The error to return when `value` is true.<br>`value`: The boolean condition to check. | `Ok ()` if `value` is false; otherwise `error`. | Returns the specified error if the value is true. |
| `isSome` | `error: 'a`<br>`option: 'b option`<br>`-> Result<'b,'a>` | `error`: The error to return when `option` is `None`.<br>`option`: The option to check. | An Ok of the unwrapped value when `Some`; otherwise `error`. | Converts an Option to a Result, using the given error if None. |
| `isNone` | `error: 'a`<br>`option: 'b option`<br>`-> Result<unit,'a>` | `error`: The error to return when `option` is `Some`.<br>`option`: The option to check. | `Ok ()` when `option` is `None`; otherwise `error` (the `Some` value is discarded). | Converts an Option to a Result, using the given error if Some. |
| `isEmpty` | `error: 'a`<br>`values: 'b seq`<br>`-> Result<unit,'a>` | `error`: The error to return when `values` is non-empty.<br>`values`: The sequence to check. | `Ok ()` if the sequence is empty; otherwise `error`. | Returns Ok if the sequence is empty, or the specified error if not. |
| `isNotEmpty` | `error: 'a`<br>`values: 'b seq`<br>`-> Result<unit,'a>` | `error`: The error to return when `values` is empty.<br>`values`: The sequence to check. | `Ok ()` if the sequence is non-empty; otherwise `error`. | Returns the specified error if the sequence is empty, or Ok if not. |
| `hasHead` | `error: 'a`<br>`values: 'b seq`<br>`-> Result<'b,'a>` | `error`: The error to return when `values` is empty.<br>`values`: The sequence to read the head of. | An Ok of the first element, or `error` if the sequence is empty. | Returns the first item of the sequence if it exists, or the specified error if the sequence is empty. |
| `areEqualTo` | `other: 'a`<br>`error: 'b`<br>`this: 'a`<br>`-> Result<unit,'b> when 'a: equality` | `other`: The value to compare against.<br>`error`: The error to return when the values differ.<br>`this`: The value being checked. | `Ok ()` if `this` equals `other`; otherwise `error`. | Returns Ok if the two values are equal, or the specified error if not. Same as requireEqualTo, but with a signature that fits normal function application better than piping. |

### `Check.string`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `hasLengthWithin` | `minLength: int`<br>`maxLength: int`<br>`error: 'a`<br>`value: string`<br>`-> Result<string,'a>` | `minLength`: The inclusive minimum allowed length.<br>`maxLength`: The inclusive maximum allowed length.<br>`error`: The error to return when the length is out of range.<br>`value`: The string to check. | An Ok of the string if its length is within range; otherwise `error`. | Converts a nullable value into a Result, using the given error if null. |

### `Check.double`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `isWithin` | `min: double`<br>`max: double`<br>`error: 'a`<br>`value: double`<br>`-> Result<double,'a>` | `min`: The inclusive lower bound.<br>`max`: The inclusive upper bound.<br>`error`: The error to return when the value is out of range.<br>`value`: The value to check. | An Ok of the value if within [`min`, `max`]; otherwise `error`. | Check if the given value fall inside a rage defined by a minimum and a maximum value. |
| `isLessThan` | `reference: double`<br>`error: 'a`<br>`value: double`<br>`-> Result<double,'a>` | `reference`: The exclusive upper bound.<br>`error`: The error to return when the value is not less than `reference`.<br>`value`: The value to check. | An Ok of the value if it is strictly less than `reference`; otherwise `error`. | Check if the given value is less than a reference value. |
| `isLessThanOrEqualTo` | `reference: double`<br>`error: 'a`<br>`value: double`<br>`-> Result<double,'a>` | `reference`: The inclusive upper bound.<br>`error`: The error to return when the value exceeds `reference`.<br>`value`: The value to check. | An Ok of the value if it is less than or equal to `reference`; otherwise `error`. | Check if the given value is less than or equal to a reference value. |
| `isGreaterThan` | `reference: double`<br>`error: 'a`<br>`value: double`<br>`-> Result<double,'a>` | `reference`: The exclusive lower bound.<br>`error`: The error to return when the value is not greater than `reference`.<br>`value`: The value to check. | An Ok of the value if it is strictly greater than `reference`; otherwise `error`. | Check if the given value is greater than a reference value. |
| `isGreaterThanOrEqualTo` | `reference: double`<br>`error: 'a`<br>`value: double`<br>`-> Result<double,'a>` | `reference`: The inclusive lower bound.<br>`error`: The error to return when the value is below `reference`.<br>`value`: The value to check. | An Ok of the value if it is greater than or equal to `reference`; otherwise `error`. | Check if the given value is greater than or equal to a reference value. |

### `Messages`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `empty` | `Messages<'M>` | none | The empty collection. | The collection with no messages. |
| `singleton` | `message: 'M`<br>`-> Messages<'M>` | `message`: The message. | The collection. | A collection with one message. |
| `ofList` | `messages: 'M list`<br>`-> Messages<'M>` | `messages`: The messages, in order. | The collection. | A collection with the messages of a list, which is shared and not copied. |
| `ofSeq` | `messages: 'M seq`<br>`-> Messages<'M>` | `messages`: The messages, in order. | The collection. | A collection with the messages of a sequence, read once. |
| `append` | `first: Messages<'M>`<br>`second: Messages<'M>`<br>`-> Messages<'M>` | `first`: The earlier messages.<br>`second`: The later messages. | All the messages of `first` followed by those of `second`. | Concatenates two collections in constant time. |
| `add` | `message: 'M`<br>`messages: Messages<'M>`<br>`-> Messages<'M>` | `message`: The new message.<br>`messages`: The existing messages. | The extended collection. | Adds a message after the existing ones, in constant time. |
| `toList` | `messages: Messages<'M>`<br>`-> 'M list` | `messages`: The collection. | The messages in order. | The messages as a list. |
| `addTo` | `collector: byref<CompilerServices.ListCollector<'M>>`<br>`messages: Messages<'M>`<br>`-> unit` | `collector`: The list being built.<br>`messages`: The messages to add. | Nothing: the collector is changed. | Appends the messages to a list under construction, as used to accumulate in a loop. |
| `map` | `mapping: ('M -> 'N)`<br>`messages: Messages<'M>`<br>`-> Messages<'N>` | `mapping`: The function.<br>`messages`: The collection. | The converted collection. | Applies a function to every message, in order. |

### `ReturnsCases`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `(\|Success\|Failure\|)` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Choice<('TSuccess * 'TMessage list),'TMessage list>` | `returns`: The input `Returns`. | The matching case with the messages as a list. | Matches a `Returns` as a Success with its warnings, or a Failure with its errors. |
| `Success` | `value: 'TSuccess`<br>`warnings: 'TMessage list`<br>`-> Returns<'TSuccess,'TMessage>` | `value`: The value.<br>`warnings`: The warnings, oldest first. | The Success. | Builds a Success. |
| `Failure` | `errors: 'TMessage list`<br>`-> Returns<'TSuccess,'TMessage>` | `errors`: The errors: at least one. | The Failure. | Builds a Failure. |
| `errorsOf` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Messages<'TMessage>` | `returns`: The input. | The errors; empty for a Success. | The errors of a Failure as a collection. |
| `failureOf` | `errors: Messages<'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `errors`: The errors: at least one. | The Failure. | Builds a Failure from a collection of errors. |
| `failureAfter` | `earlier: Messages<'TMessage>`<br>`first: 'TMessage`<br>`rest: Messages<'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `earlier`: The warnings raised before the failure.<br>`first`: The first error.<br>`rest`: The following errors. | The Failure holding the earlier warnings, then the errors. | Builds a Failure whose errors follow the warnings raised before it (chronological order). |

### `Returns`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `ok` | `x: 'TSuccess`<br>`-> Returns<'TSuccess,'TMessage>` | `x`: The input value. | A Success carrying `x` and an empty warning list. | Wraps a value in a Success of a `Returns` (result) type (without any warning messages). |
| `warn` | `msg: 'TMessage`<br>`x: 'TSuccess`<br>`-> Returns<'TSuccess,'TMessage>` | `msg`: The Warning Message associated to the Success value.<br>`x`: The Success value. | A Success carrying `x` and a single-element warning list containing `msg`. | Wraps a value in a Success of a `Returns` (result) type and adds a single warning message. |
| `warnMany` | `msgs: 'TMessage seq`<br>`x: 'TSuccess`<br>`-> Returns<'TSuccess,'TMessage>` | `msgs`: The list of Warning Message associated to the Success value.<br>`x`: The Success value. | A Success carrying `x` and the given sequence of warnings materialized as a list. | Wraps a value in a Success of a `Returns` (result) type and adds a single warning message. |
| `warnIf` | `predicate: ('TSuccess -> bool)`<br>`message: 'TMessage`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `predicate`: Condition evaluated against the current Success value.<br>`message`: Warning message to append when the predicate is true.<br>`returns`: The input `Returns` (result) type. | The input with `message` appended to its warnings when the predicate matches; otherwise the input unchanged. | Appends a single warning to the current Success value if the predicate holds; passes through unchanged otherwise. Failures are always propagated unchanged. |
| `warnIfLazy` | `predicate: ('TSuccess -> bool)`<br>`buildMessage: (unit -> 'TMessage)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `predicate`: Condition evaluated against the current Success value.<br>`buildMessage`: Thunk that produces the warning message; invoked only when `predicate` returns true.<br>`returns`: The input `Returns` (result) type. | The input with the built message appended to its warnings when the predicate matches; otherwise the input unchanged. | Lazy-message variant of `warnIf`: appends a warning to the current Success value if the predicate holds, invoking the supplied thunk to build the message only when needed. Failures and non-matching Successes are propagated unchanged and the thunk is not evaluated. |
| `warnIfWith` | `predicate: ('TSuccess -> bool)`<br>`buildMessage: ('TSuccess -> 'TMessage)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `predicate`: Condition evaluated against the current Success value.<br>`buildMessage`: Function that receives the Success value and produces the warning message; invoked only when `predicate` returns true.<br>`returns`: The input `Returns` (result) type. | The input with the built message appended to its warnings when the predicate matches; otherwise the input unchanged. | Value-aware variant of `warnIf`: appends a warning to the current Success value if the predicate holds, passing the Success value to the message-building function. Failures and non-matching Successes are propagated unchanged and `buildMessage` is not invoked. |
| `filter` | `predicate: ('TSuccess -> bool)`<br>`message: 'TMessage`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `predicate`: The condition the Success value must satisfy to stay a Success.<br>`message`: The error message used when the predicate does not hold.<br>`returns`: The input `Returns` (result) type. | The input unchanged when it is a Failure or its value satisfies the predicate; otherwise a Failure of `message` followed by the former warnings. | Post-condition check: turns a Success into a Failure when the predicate does NOT hold for its value. Successes that satisfy the predicate, and Failures, are propagated unchanged. |
| `filterWith` | `predicate: ('TSuccess -> bool)`<br>`buildMessage: ('TSuccess -> 'TMessage)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `predicate`: The condition the Success value must satisfy to stay a Success.<br>`buildMessage`: Builds the error message from the offending value; invoked only when the predicate is false.<br>`returns`: The input `Returns` (result) type. | The input unchanged when it is a Failure or its value satisfies the predicate; otherwise a Failure of the built message followed by the former warnings. | Lazy, value-aware variant of `filter`: turns a Success into a Failure when the predicate does NOT hold, building the error message from the value only in that case. |
| `fail` | `msg: 'TMessage`<br>`-> Returns<'TSuccess,'TMessage>` | `msg`: The Failure Message associated to the Failure status. | A Failure carrying a single-element error list containing `msg`. | Wraps a single message in a Failure of a `Returns` (result) type. |
| `failMany` | `msgs: 'TMessage seq`<br>`-> Returns<'TSuccess,'TMessage>` | `msgs`: The list of Failure Messages associated to the Failure status. | A Failure carrying the given sequence of errors materialized as a list. | Wraps a list of message in a Failure of a `Returns` (result) type. |
| `failOnWarnings` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `returns`: The input `Returns` (result) type. | A Failure carrying the former warnings when the input was a Success with at least one warning; otherwise the input unchanged (clean Success or already-a-Failure). | Change the Success status of a `Returns` (result) type into a Failure status, if it contain any warning messages, transferring all the Warning Messages into the Failure container. |
| `recover` | `compensation: ('TMessage list`<br>`-> Returns<'TSuccess,'TMessage>)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `compensation`: Receives the error messages and returns the replacement `Returns`.<br>`returns`: The input `Returns` (result) type. | The input unchanged when it is a Success; otherwise the result of `compensation`. | Error recovery: hands the errors of a Failure to a compensation function, whose result (a fallback Success, or a different Failure) replaces it. Successes are propagated unchanged and the function is not invoked. |
| `defaultValue` | `value: 'TSuccess`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `value`: The default value.<br>`returns`: The input `Returns` (result) type. | The Success value, or `value` when the input is a Failure. | Takes a `Returns` (result) container and extract its Value in case of Success. Otherwise, returns the given (DEFAULT) value in case of Failure. |
| `defaultWith` | `compensation: ('TMessage list -> 'TSuccess)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `compensation`: The function that work as a selector to return the prover default value.<br>`returns`: The input `Returns` (result) type. | The Success value, or the result of applying `compensation` to the accumulated errors when the input is a Failure. | Takes a `Returns` (result) container and extract its Value in case of Success. Otherwise, determine which (default) Value has to be to returned, in base to the generated list of Errors, using a given function as selector. |
| `valueOrFailwith` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `returns`: The input `Returns` (result) type. | The Success value. | Takes a `Returns` (result) container and extract its Value in case of Success. Otherwise, raise/throw an exception with the list of Failure Messages associated to the Failure status. |
| `tryCatch` | `givenFunction: ('TSuccess1 -> 'TSuccess2)`<br>`value: 'TSuccess1`<br>`-> Returns<'TSuccess2,exn>` | `givenFunction`: The function to be applied to the input value (that may raise an exception!).<br>`value`: The input value. | A Success of the function's result, or a Failure carrying the caught exception. | Creates a safe version of the supplied function, applying the given function to the specified input Value and catch its output as a `Returns` (result) container, instead of throwing any internally raised exception/s. |
| `(\|Pass\|Warn\|Fail\|)` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Choice<'TSuccess,('TSuccess * 'TMessage list),'TMessage list>` | `returns`: The input `Returns` (result) type. | `Pass value` for a warning-free Success, `Warn (value, msgs)` for a Success carrying warnings, or `Fail msgs` for a Failure. | Takes a `Returns` (result) container and transfor it into an Active Pattern result (\|Pass\|Warn\|Fail\|). |
| `isSuccess` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> bool` | `returns`: The input `Returns` (result) type. | Returns True if the input `Returns` (result) container is a Success, otherwise False if it is a Failure. | Takes a `Returns` (result) container and check if it is a Success. |
| `isFailure` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> bool` | `returns`: The input `Returns` (result)) type. | Returns True if the input `Returns` (result) container is a Failure, otherwise False if it is a Success. | Takes a `Returns` (result) container and check if it is a Failure. |
| `hasWarnings` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> bool` | `returns`: The input `Returns` (result) type. | Returns True if the input `Returns` (result) container has some messages, otherwise False. | Takes a `Returns` (result) container and check if it has some Warning Messages. |
| `toOption` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> ('TSuccess * 'TMessage list) option` | `returns`: The input `Returns` (result) type. | `Some (value, warnings)` for a Success; `None` for a Failure (the error messages are discarded). | Takes a `Returns` (result) container and transform it into an Option container. |
| `ofOption` | `failureMessage: 'TMessage`<br>`option: 'TSuccess option`<br>`-> Returns<'TSuccess,'TMessage>` | `failureMessage`: The message to use for the Failure produced when the option is None.<br>`option`: The input option type. | A Success wrapping the option's value when `Some`; otherwise a Failure carrying `failureMessage`. | Takes a Option and transform it into an `Returns` (result) container. If Some then its Value is wrapped into a Success otherwise returns a Failure with the specified message. |
| `toValueOption` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> ('TSuccess * 'TMessage list) voption` | `returns`: The input `Returns` (result) type. | `ValueSome (value, warnings)` for a Success; `ValueNone` for a Failure (the error messages are discarded). | Takes a `Returns` (result) container and transforms it into a `ValueOption` (a struct option: no allocation for the option itself). Same shape as `toOption`. |
| `ofValueOption` | `failureMessage: 'TMessage`<br>`option: 'TSuccess voption`<br>`-> Returns<'TSuccess,'TMessage>` | `failureMessage`: The message to use for the Failure produced when the option is `ValueNone`.<br>`option`: The input value-option type. | A Success wrapping the value when `ValueSome`; otherwise a Failure carrying `failureMessage`. | Takes a `ValueOption` and transforms it into a `Returns` (result) container. If `ValueSome` its value is wrapped into a Success, otherwise a Failure with the specified message is returned. |
| `iter` | `action: ('TSuccess -> unit)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> unit` | `action`: The function applied to the Success value, for its side effect.<br>`returns`: The input `Returns` (result) type. | Unit: the function is called only for its side effect. | Executes `action` on the value of a Success. Does nothing for a Failure. The warnings are ignored. |
| `exists` | `predicate: ('TSuccess -> bool)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> bool` | `predicate`: The condition the Success value has to satisfy.<br>`returns`: The input `Returns` (result) type. | `false` for a Failure; otherwise the result of `predicate` on the Success value. | Tests the value of a Success against a predicate. |
| `forall` | `predicate: ('TSuccess -> bool)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> bool` | `predicate`: The condition the Success value has to satisfy.<br>`returns`: The input `Returns` (result) type. | `true` for a Failure; otherwise the result of `predicate` on the Success value. | Tests the value of a Success against a predicate, vacuously holding for a Failure (as `Result.forall`). |
| `contains` | `value: 'TSuccess`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> bool when 'TSuccess: equality` | `value`: The value to test for equality.<br>`returns`: The input `Returns` (result) type. | `true` for a Success whose value equals `value`; otherwise `false`. | Tests whether the container is a Success holding a value equal to `value`. |
| `count` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> int` | `returns`: The input `Returns` (result) type. | 0 or 1. | Number of values held: 0 for a Failure, 1 for a Success (whatever its warnings). |
| `toList` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess list` | `returns`: The input `Returns` (result) type. | `[]` for a Failure; `[value]` for a Success. | Converts the container to a list of length 0 (Failure) or 1 (Success). The warnings are dropped. |
| `toArray` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess array` | `returns`: The input `Returns` (result) type. | `[\|\|]` for a Failure; `[\| value \|]` for a Success. | Converts the container to an array of length 0 (Failure) or 1 (Success). The warnings are dropped. |
| `foldValue` | `folder: ('State -> 'TSuccess -> 'State)`<br>`state: 'State`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> 'State` | `folder`: Updates the state from the Success value.<br>`state`: The initial state.<br>`returns`: The input `Returns` (result) type. | The initial state for a Failure; otherwise `folder state value`. The warnings are ignored. | Folds the value of a Success into a state: the counterpart of `Result.fold` for a single `Returns`. Not to be confused with `fold`, which folds a SEQUENCE of `Returns` values into a `Returns`. |
| `foldBack` | `folder: ('TSuccess -> 'State -> 'State)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`state: 'State`<br>`-> 'State` | `folder`: Updates the state from the Success value.<br>`returns`: The input `Returns` (result) type.<br>`state`: The initial state. | The initial state for a Failure; otherwise `folder value state`. The warnings are ignored. | Like `foldValue` with the container before the state (the counterpart of `Result.foldBack`). |
| `toChoice` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Choice<('TSuccess * 'TMessage list),'TMessage list>` | `returns`: The input `Returns` (result) type. | `Choice1Of2 (value, warnings)` for a Success; `Choice2Of2 errors` for a Failure. | Converts a `Returns` (result) container into a Choice container. |
| `ofChoice` | `choice: Choice<('TSuccess * 'TMessage list),'TMessage list>`<br>`-> Returns<'TSuccess,'TMessage>` | `choice`: The input choice type: Choice1Of2 (value, warnings) for success, Choice2Of2 errors for failure. | A Success wrapping the Choice1Of2 payload, or a Failure wrapping the Choice2Of2 errors. | Converts a Choice into a r`Returns` (result) container. |
| `toResult` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Result<('TSuccess * 'TMessage list),'TMessage list>` | `returns`: The input `Returns` (result) type. | `Result.Ok (value, warnings)` for a Success; `Result.Error errors` for a Failure. | Converts a `Returns` (result) container into a Choice. |
| `ofResult` | `result: Result<('TSuccess * 'TMessage list),'TMessage list>`<br>`-> Returns<'TSuccess,'TMessage>` | `result`: A Result whose Ok case carries a value together with its warnings. | A Success carrying the Ok payload, or a Failure carrying the Error payload. | Converts a Result into a `Returns` (result) container. |
| `ofPlainResult` | `result: Result<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `result`: The input plain Result. | A warning-free Success of the Ok value, or a single-error Failure of the Error value. | Converts a plain (warning-less, single-error) `Result<'TSuccess,'TMessage>` into a `Returns` (result) container. |
| `toPlainResult` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Result<'TSuccess,'TMessage list>` | `returns`: The input `Returns` (result) type. | `Ok value` for a Success (warnings dropped); `Error errors` for a Failure. | Converts a `Returns` (result) container into a plain `Result<'TSuccess,'TMessage list>`. WARNINGS ARE DISCARDED: a Success with warnings becomes an `Ok` of the bare value. |
| `either` | `fSuccess: ('TSuccess * 'TMessage list -> 'a)`<br>`fFailure: ('TMessage list -> 'a)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> 'a` | `fSuccess`: Function to be applied to source, if it contains a Success value.<br>`fFailure`: Function to be applied to source, if it contains a Failure value.<br>`returns`: The input `Returns` (result) type. | The result of applying either functions. | Takes an input `Returns` (result) container, and: if it is a Success, maps its Success Value, along with its Warning Messages (if any), with the given "fSuccess" function; if it is a Failure, maps it Error Messages with the given "fFailure" function. |
| `appendMessages` | `messages: 'TMessage list`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `messages`: The given (new) messages to be appended the existing waring or error messages.<br>`returns`: The input `Returns` (result) type. | The result of merging the given (new) messages to the existing warning or error messages, in base of the current status of the input `Returns` (result) container. | Takes an input `Returns` (result) container, and: if it is a Success, appends the given (new) messages to the existing warning messages (if any) if it is a Failure, appends the given (new) messages to the existing error messages. |
| `appendMessage` | `message: 'TMessage`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `message`: The given (new) message to be appended the existing waring or error messages.<br>`returns`: The input `Returns` (result) type. | The result of merging the given (new) message to the existing warning or error messages, in base of the current status of the input `Returns` (result) container. | Takes an input `Returns` (result) container, and: if it is a Success, appends the given (new) message to the existing warning messages (if any) if it is a Failure, appends the given (new) message to the existing error messages. |
| `bind` | `switchFunction: [<InlineIfLambda>] switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`returns: Returns<'TSuccess1,'TMessage>`<br>`-> Returns<'TSuccess2,'TMessage>` | `switchFunction`: The given SWITH function to be applied to the Success Value of the input (must return a `Returns` (result) container).<br>`returns`: The input `Returns` (result) type. | The Failure unchanged if the input failed; otherwise the result of `switchFunction` with the input's warnings folded in. | Takes an input `Returns` (result) container, and: if it is a Success, applies the given SWITCH function to the Success Value of the input. Any new warning messages are concatenated to the existing warning messages. if it is a Failure, the existing error messages are propagated. |
| `apply` | `wrappedSuccessFunction: Returns<('TSuccess1`<br>`-> 'TSuccess2),'TMessage>`<br>`returns: Returns<'TSuccess1,'TMessage>`<br>`-> Returns<'TSuccess2,'TMessage>` | `wrappedSuccessFunction`: The given function, wrapped inside a `Returns` (result) container, to be applied to the input Success Value.<br>`returns`: The input `Returns` (result) type. | The result of applying either functions. | Takes a given function ( 'TSuccess1 -&gt; 'TSuccess2 ) [already wrapped inside a Success or Failure `Returns` (result) container] and an input `Returns` (result) container, then: if both the `Returns` (result) containers are a Success, maps the given Success Value, with the given "fSuccess" function. Any new warning messages are concatenated with the existing warning messages; if both the `Returns` (result) containers are a Failure, their error messages are concatenated; otherwise the existing error messages of one of the two function and input `Returns` (result) container is propagated. |
| `map` | `successFunction: ('TSuccess1 -> 'TSuccess2)`<br>`returns: Returns<'TSuccess1,'TMessage>`<br>`-> Returns<'TSuccess2,'TMessage>` | `successFunction`: The given function to be applied to the input Success Value.<br>`returns`: The input `Returns` (result) type. | A Success of the transformed value (warnings preserved), or the original Failure. | Takes a given function ( 'TSuccess1 -&gt; 'TSuccess2 ) and an input `Returns` (result) container, then: if the input `Returns` (result) container is a Success, maps its Success Value with the given "fSuccess" function. Any of its warning messages are propagated; if the input `Returns` (result) containers is a Failure, its error messages are propagated. |
| `mapMessages` | `conversionFunction: ('TMessage1`<br>`-> 'TMessage2)`<br>`returns: Returns<'TSuccess,'TMessage1>`<br>`-> Returns<'TSuccess,'TMessage2>` | `conversionFunction`: The conversion function (common for both the Warning and Error Message).<br>`returns`: The input `Returns` (result) type. | The same case (Success/Failure) with every message transformed by `conversionFunction`. | Maps the given function over all existing warning and failure messages of a `Returns` (result) container (if any). It works as a sort of Trasformation/Conversion Function of the warning and failure message type. |
| `mapWarnings` | `f: ('TMessage -> 'TMessage)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `f`: The function used to transform each warning message.<br>`returns`: The input `Returns` (result) type. | A Success with transformed warnings, or the original Failure untouched. | Transforms only the warning messages on a Success using the given function. The Success value and any Failure error messages are propagated unchanged. |
| `mapErrors` | `f: ('TMessage -> 'TMessage)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `f`: The function used to transform each error message.<br>`returns`: The input `Returns` (result) type. | A Failure with transformed errors, or the original Success untouched. | Transforms only the error messages on a Failure using the given function. The Failure errors are remapped; Success values and warnings are propagated unchanged. |
| `dedupeWarnings` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage> when 'TMessage: equality` | `returns`: The input `Returns` (result) type. | A Success with duplicate warnings removed (first-occurrence order kept), or the original Failure untouched. | Removes duplicate warnings from a Success, keeping the first occurrence of each and preserving the order of the warnings that remain. Failures are propagated unchanged. |
| `summariseWarnings` | `key: ('TMessage -> 'Key)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,('TMessage * int)> when 'Key: equality` | `key`: Projects each warning to the key it is grouped by.<br>`returns`: The input `Returns` (result) type. | A Success whose warnings are (first warning, count) pairs, one per distinct key; or a Failure whose errors are each paired with 1. | Collapses the warnings of a Success by a key, returning each distinct warning (the first one seen for its key) together with the number of warnings that shared that key, in first-occurrence order. Error messages of a Failure are NOT collapsed: each is carried through with a count of 1. |
| `withContextBy` | `annotate: ('Context`<br>`-> 'TMessage`<br>`-> 'TMessage)`<br>`context: 'Context`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `annotate`: Attaches the context to a single message.<br>`context`: The context label (typically a string naming the current step).<br>`returns`: The input `Returns` (result) type. | The Failure with every error annotated, or the original Success untouched. | Annotates every error message of a Failure with a context label, using a caller-supplied annotation function, so that nested calls build a breadcrumb trail of where the failure travelled. Successes (and their warnings) are propagated unchanged. |
| `map2` | `successFunction: ('TSuccess1`<br>`-> 'TSuccess2`<br>`-> 'TSuccess3)`<br>`returns1: Returns<'TSuccess1,'TMessage>`<br>`returns2: Returns<'TSuccess2,'TMessage>`<br>`-> Returns<'TSuccess3,'TMessage>` | `successFunction`: The given function to be applied to the input Success Value.<br>`returns1`: The first input `Returns` (result) type.<br>`returns2`: The second input `Returns` (result) type. | The combined Success (warnings from both merged), or the (accumulated, per `apply`) Failure. | Takes a given function ('TSuccess1 -&gt; 'TSuccess2 -&gt; 'TSuccess3) and an input `Returns` (result) container, then: if the two input `Returns` (result) container are a Success, maps their Success Values with the given "fSuccess" function. Any of its warning messages are propagated; if the input `Returns` (result) containers is a Failure, its error messages are propagated. |
| `map3` | `successFunction: ('TSuccess1`<br>`-> 'TSuccess2`<br>`-> 'TSuccess3`<br>`-> 'a)`<br>`returns1: Returns<'TSuccess1,'TMessage>`<br>`returns2: Returns<'TSuccess2,'TMessage>`<br>`returns3: Returns<'TSuccess3,'TMessage>`<br>`-> Returns<'a,'TMessage>` | `successFunction`: The 3-argument function to lift and apply.<br>`returns1`: The first input `Returns` (result) type.<br>`returns2`: The second input `Returns` (result) type.<br>`returns3`: The third input `Returns` (result) type. | The combined Success (warnings from all three merged), or the accumulated Failure. | Applies the given function, lifted/wrapped inside a results (return) container in the Success status, to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing errors of the input container are propagated. The given function doesn't return a `Returns` (result) container. ( Synonym of "lift" `lift` ). The function is applied to the first returns argument, then to the second returns argument, then to the third returns argument. |
| `map4` | `successFunction: ('TSuccess1`<br>`-> 'TSuccess2`<br>`-> 'TSuccess3`<br>`-> 'TSuccess4`<br>`-> 'a)`<br>`returns1: Returns<'TSuccess1,'TMessage>`<br>`returns2: Returns<'TSuccess2,'TMessage>`<br>`returns3: Returns<'TSuccess3,'TMessage>`<br>`returns4: Returns<'TSuccess4,'TMessage>`<br>`-> Returns<'a,'TMessage>` | `successFunction`: The 4-argument function to lift and apply.<br>`returns1`: The first input `Returns` (result) type.<br>`returns2`: The second input `Returns` (result) type.<br>`returns3`: The third input `Returns` (result) type.<br>`returns4`: The fourth input `Returns` (result) type. | The combined Success (warnings from all four merged), or the accumulated Failure. | Applies the given function, lifted/wrapped inside a results (return) container in the Success status, to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing errors of the input container are propagated. The given function doesn't return a `Returns` (result) container. ( Synonym of "lift" `lift` ). The function is applied to the first returns argument, then to the second returns argument, then to the third returns argument, then to the fourth returns argument. |
| `flatten` | `returns: Returns<Returns<'TSuccess,'TMessage>,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `returns`: The nested `Returns` (result) container. | A single Success of the value when it was nested with Success, or the Failure messages. | Flattens two nested `Returns` (result) container. |
| `merge` | `addSuccess: ('TSuccess1`<br>`-> 'TSuccess2`<br>`-> 'TSuccess3)`<br>`addFailure: ('TMessage list`<br>`-> 'TMessage list`<br>`-> 'TMessage list)`<br>`returns1: Returns<'TSuccess1,'TMessage>`<br>`returns2: Returns<'TSuccess2,'TMessage>`<br>`-> Returns<'TSuccess3,'TMessage>` | `addSuccess`: The given function that define the mergin operation on success values.<br>`addFailure`: The given function that define the mergin operation on erro messages.<br>`returns1`: The first input `Returns` (result) type.<br>`returns2`: The second input `Returns` (result) type. | The merged Success, the merged Failure, or whichever single Failure applies. | Takes two input `Returns` (result) container, then: If both the `Returns` (result) containers are a Success, apply the given merging function on the Success Value of the two inputs. Their warning messages are concatenated together; If both the `Returns` (result) containers are a Failure, their error messages are concatenated together; Otherwise the existing error messages of one of the two function and input `Returns` (result) container are propagated. |
| `fold` | `folder: ('SuccessState`<br>`-> 'TSuccess`<br>`-> 'SuccessState)`<br>`state: Returns<'SuccessState,'Message>`<br>`returns: Returns<'TSuccess,'Message> seq`<br>`-> Returns<'SuccessState,'Message>` | `folder`: Combines the running success state with each element's success value.<br>`state`: The initial (seed) `Returns` value the fold starts from.<br>`returns`: The sequence of `Returns` values to fold over. | The final accumulated Success (all warnings collected, in order), or Failure (all errors collected, in order) once any element fails. | Collects a sequence of `Returns` (result) container and accumulates their values . If the sequence contains successes only, any warning messages will be folded together and propagated as an success. If the sequence contains one or more errors, all the error messages will be folded together and propagated as an error. |
| `foldSteps` | `step: ('State`<br>`-> 'T`<br>`-> Returns<'State,'TMessage>)`<br>`initial: 'State`<br>`items: 'T seq`<br>`-> Returns<'State,'TMessage>` | `step`: Computes the next state from the current state and an item.<br>`initial`: The state before the first item.<br>`items`: The items to step through, in order. | A Success of the final state with every step's warnings in order, or a Failure with the earlier warnings followed by the first failing step's errors. | Threads a state through a sequence of items, one sequential step per item (a monadic fold, "foldM"): each step receives the current state and the next item and returns the next state as a `Returns`, possibly with warnings. STOPS AT THE FIRST FAILING STEP; the remaining items are not visited. |
| `eitherTee` | `fSuccess: ('TSuccess * 'TMessage list`<br>`-> unit)`<br>`fFailure: ('TMessage list -> unit)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `fSuccess`: Side-effecting function invoked with (value, warnings) on Success.<br>`fFailure`: Side-effecting function invoked with the errors on Failure.<br>`returns`: The input `Returns` (result) type. | The original `returns`, unchanged. | Takes an input `Returns` (result) container, and: if it is a Success, it executes the given Success function on the (Success) Value and on its warning messages. if it is a Failure, it executes the given Failure function on the error messages. NOTE: the input `Returns` (result) containe is propagated unchanged. |
| `successTee` | `successFunction: ('TSuccess * 'TMessage list`<br>`-> unit)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `successFunction`: Side-effecting function invoked with (value, warnings) on Success; ignored on Failure.<br>`returns`: The input `Returns` (result) type. | The original `returns`, unchanged. | Takes an input `Returns` (result) container and executes the given Success function on the (Success) Value and on its warning messages only. NOTE: the input `Returns` (result) containe is propagated unchanged. |
| `failureTee` | `failureFunction: ('TMessage list -> unit)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `failureFunction`: Side-effecting function invoked with the errors on Failure; ignored on Success.<br>`returns`: The input `Returns` (result) type. | The original `returns`, unchanged. | Takes an input `Returns` (result) container and executes the given Failure function on the Error Messages only. NOTE: the input `Returns` (result) container is propagated unchanged. |
| `log` | `logger: (string -> unit)`<br>`record: bool`<br>`message: string`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> Returns<'TSuccess,'TMessage>` | `logger`: The sink that receives the formatted log line (e.g. `Console.WriteLine`, a logging framework call, etc.).<br>`record`: Boolean value to indicate ioif teh Log action need to be performed (TRUE) or skipped (FALSE).<br>`message`: A description message.<br>`returns`: The input `Returns` (result) type. | The original `returns`, unchanged (logging is a side effect only). | Takes an input `Returns` (result) container, and: if it is a Success, perform a log action on the Success Value, along with its Warning Messages (if any), with the given "logSuccess" function; if it is a Failure, perform a log action on the Error Messages with the given "logFailure" function. |
| `compose` | `switchFunction1: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`switchFunction2: ('TSuccess2`<br>`-> Returns<'TSuccess3,'TMessage>)`<br>`value: 'TSuccess1`<br>`-> Returns<'TSuccess3,'TMessage>` | `switchFunction1`: The first switch function to run.<br>`switchFunction2`: The second switch function to run, only if the first one succeeded.<br>`value`: The input value fed into `switchFunction1`. | The result of running both switch functions in sequence, short-circuiting on the first failure. | Compose two given (SWITCH) functions in series (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. Note: the infix operator version is: "&gt;=&gt;". |
| `plus` | `addSuccess: ('a -> 'b -> 'c)`<br>`addFailure: ('d list -> 'd list -> 'd list)`<br>`switchFunction1: ('e -> Returns<'a,'d>)`<br>`switchFunction2: ('e -> Returns<'b,'d>)`<br>`value: 'e`<br>`-> Returns<'c,'d>` | `addSuccess`: Define the behavior of the plus (composition), in case of success of both the input sources.<br>`addFailure`: Define the behavior of the plus (composition), in case of failure of both the input sources.<br>`switchFunction1`: The first switch function to run against `value`.<br>`switchFunction2`: The second switch function to run against `value`.<br>`value`: The shared input value fed into both switch functions. | The merged Success, the merged Failure, or whichever single Failure applies. | Compose two given (SWITCH) functions in parallel with an AND logic (bind switchFunction1 + bind switchFunction2). The behavior of the composition shall be specified by two other additional functions: By the "addSuccess" function in case of Success of "successFunction1 returns" and "successFunction2 returns". By the "addFailure" function in case of Failure of "successFunction1 returns" and "successFunction2 returns". The given (SHWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container in parallel. Note: this composition may accumulate errors, if this behavior is implemented in the "addFailure" function. Note: the infix operator version is: "&&&". |
| `tee` | `successFunction: ('TSuccess1 -> 'TSuccess2)`<br>`value: 'TSuccess1`<br>`-> 'TSuccess1` | `successFunction`: The side-effecting function to run against `value`; its result is discarded.<br>`value`: The value to pass through unchanged. | `value`, unchanged. | Applies the given "dead-end function" to a "value" and return the input "value" ignoring the results of the given function. ("&gt;=&gt; toSwitchFunction" is exactly the same as "&gt;&gt; map"). |
| `partition` | `returns: Returns<'TSuccess,'TMessage> list`<br>`-> ('TSuccess * 'TMessage list) list * 'TMessage list list` | `returns`: The list of `Returns` values to partition. | A tuple with both resulting lists, Oks are in the first list. | Creates two lists by classifying the values depending on whether they were wrapped with Ok or Error. |
| `zip` | `x1: Returns<'a,'b>`<br>`x2: Returns<'c,'b>`<br>`-> Returns<('a * 'c),'b>` | `x1`: The first `Returns` value.<br>`x2`: The second `Returns` value. | A Success of the tupled values (warnings merged) if both succeeded; otherwise the first Failure encountered (x1 takes priority over x2). | Takes two results and returns a tuple of the pair |
| `traverseList` | `switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 list`<br>`-> Returns<'TSuccess2 list,'TMessage>` | `switchFunction`: The function applied to each input element, producing a `Returns` per element.<br>`inputs`: The list of values to map and combine. | A Success of the list of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with every accumulated error, in order. | Maps each element of a list through a switch function and collects results into a single Returns. ACCUMULATES ALL FAILURES (applicative semantics, does NOT stop at the first failure): the switch function runs on every element, and if any element fails, the errors of every failing element are merged, in order. |
| `sequenceList` | `returns: Returns<'TSuccess,'TMessage> list`<br>`-> Returns<'TSuccess list,'TMessage>` | `returns`: The list of `Returns` values to sequence. | A Success of the list of values (warnings merged) if every element succeeded; otherwise a Failure with every accumulated error. | Converts a list of Returns into a Returns of a list, accumulating all errors if any element is a Failure. Equivalent to traverseList id. |
| `traverseListFailFast` | `switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 list`<br>`-> Returns<'TSuccess2 list,'TMessage>` | `switchFunction`: The function applied to each input element, producing a `Returns` per element.<br>`inputs`: The list of values to map and combine. | A Success of the list of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with the earlier warnings followed by the first failing element's errors. | Maps each element of a list through a switch function and collects results into a single Returns, STOPPING AT THE FIRST FAILURE (sequential semantics, like chaining with `>>=`): the switch function is not invoked on any element after the first failing one. |
| `traverseArray` | `switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 array`<br>`-> Returns<'TSuccess2 array,'TMessage>` | `switchFunction`: The function applied to each input element, producing a `Returns` per element.<br>`inputs`: The array of values to map and combine. | A Success of the array of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with every accumulated error, in order. | Array counterpart of `traverseList`: maps each element through a switch function and collects the results into a single Returns of an array. ACCUMULATES ALL FAILURES (does NOT stop at the first failure). |
| `traverseArrayFailFast` | `switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 array`<br>`-> Returns<'TSuccess2 array,'TMessage>` | `switchFunction`: The function applied to each input element, producing a `Returns` per element.<br>`inputs`: The array of values to map and combine. | A Success of the array of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with the earlier warnings followed by the first failing element's errors. | Array counterpart of `traverseListFailFast`: maps each element through a switch function and collects the results into a single Returns of an array, STOPPING AT THE FIRST FAILURE. |
| `validateAll` | `validators: ('TSuccess`<br>`-> Returns<unit,'TMessage>) list`<br>`value: 'TSuccess`<br>`-> Returns<'TSuccess,'TMessage>` | `validators`: The independent validators to run against `value`.<br>`value`: The value being validated; also the value returned on overall success. | A Success of `value` with every warning merged, or a Failure with every error merged. | Runs every validator in the list against the same input value and collects ALL errors and warnings. Each validator must return a `Returns<unit,'TMessage>` — unit on success, messages on warning/failure. If every validator succeeds, returns a Success of the original value with all warnings merged. If any validator fails, returns a Failure with every accumulated error (no short-circuiting). |

### `Returns.Operators`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `(>>=)` | `returns: Returns<'a,'b>`<br>`successFunction: [<InlineIfLambda>] successFunction: ('a`<br>`-> Returns<'c,'b>)`<br>`-> Returns<'c,'b>` | `returns`: The input `Returns` (result) container.<br>`successFunction`: The switch function to bind with. | The result of `Returns.bind successFunction returns`. | Applies the given (SWITCH) function to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing errors of the input container are propagated. The given (SWITCH) function must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this bind does not accumulate errors. Note: this is the infix operator version of "Results.bind". |
| `(>=>)` | `switchFunction1: ('a -> Returns<'b,'c>)`<br>`switchFunction2: ('b -> Returns<'d,'c>)`<br>`-> ('a -> Returns<'d,'c>)` | `switchFunction1`: The first switch function to run.<br>`switchFunction2`: The second switch function to run, only if the first one succeeded. | A single function equivalent to running `switchFunction1` then `switchFunction2` in sequence. | This is the infix operator version of "Results.compose". Compose two given (SWITCH) functions in series (RIGHT COMPOSITION) (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. |
| `(<=<)` | `successFunction2: ('a -> Returns<'b,'c>)`<br>`successFunction1: ('d -> Returns<'a,'c>)`<br>`-> ('d -> Returns<'b,'c>)` | `successFunction2`: The second (right-hand) switch function, applied last.<br>`successFunction1`: The first (left-hand) switch function, applied first. | A single function equivalent to running `successFunction1` then `successFunction2` in sequence. | This is the infix operator version of "Results.compose". Compose two given (SWITCH) functions in series (LEFT COMPOSITION) (i.e.: bind successFunction1 &gt;&gt; bind switchFunction2). The given (SWITCH) functions must return a `Returns` (result) container. Note: useful for composing `Returns` (result) container sequentially. Note: this composition does not accumulate errors. |
| `(<!>)` | `successFunction: ('a -> 'b)`<br>`-> (Returns<'a,'c> -> Returns<'b,'c>)` | `successFunction`: The plain function to lift and map with. | A function `Returns<'a,'c> -> Returns<'b,'c>` equivalent to `Returns.map successFunction`. | This is the infix operator version of "Results.lift". Applies the given function, lifted/wrapped inside a a Success results (return) container, to the Success Value of the given input `Returns` (result) container, if the input container is in a Succeeded status, otherwise the existing error of the input container is propagated. |
| `(<*>)` | `wrappedSuccessFunction: Returns<('a`<br>`-> 'b),'c>`<br>`-> (Returns<'a,'c> -> Returns<'b,'c>)` | `wrappedSuccessFunction`: The function already wrapped in a `Returns` container. | A function `Returns<'a,'c> -> Returns<'b,'c>` equivalent to `Returns.apply wrappedSuccessFunction`. | This is the infix operator version of "Results.apply". Applies the given function, already wrapped inside a Success or Failure results (return) container, to the Success Value of the given input `Returns` (result) container, if both the containers are in a Succeeded status, otherwise the existing error of either the two (input and function) containers is propagated. |
| `(&&&)` | `switchFunction1: ('a -> Returns<'b,'c>)`<br>`switchFunction2: ('a -> Returns<'d,'c>)`<br>`value: 'a`<br>`-> Returns<'b,'c>` | `switchFunction1`: The first switch function to run against the shared input.<br>`switchFunction2`: The second switch function to run against the shared input.<br>`value`: The input given to both switch functions. | A single function running both switch functions in parallel, keeping the first Success value and concatenating errors on double failure. | Runs two switch functions in parallel, with AND logic, on the same input. On double success the value of the first branch is kept and the warnings of both are collected; if either fails the result is a Failure, and the errors of both branches are accumulated. |

### `ReturnsParallel`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `traverseArray` | `options: ParallelOptions`<br>`switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 array`<br>`-> Returns<'TSuccess2 array,'TMessage>` | `options`: Degree of parallelism and cancellation (e.g. `ParallelOptions(MaxDegreeOfParallelism = 4)`).<br>`switchFunction`: A thread-safe function from an item to a `Returns`.<br>`inputs`: The items. | A Success of the values (warnings in input order) or a Failure with every error, in input order. | Applies `switchFunction` to every item in parallel and accumulates ALL failures, like `Returns.traverseArray`. Same result as the sequential function. |
| `traverseArrayFailFast` | `options: ParallelOptions`<br>`switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 array`<br>`-> Returns<'TSuccess2 array,'TMessage>` | `options`: Degree of parallelism and cancellation.<br>`switchFunction`: A thread-safe function from an item to a `Returns`.<br>`inputs`: The items. | A Success of the values, or the first Failure with the warnings collected before it. | Like `traverseArray` but stops at the first Failure by index, like `Returns.traverseArrayFailFast`. Items above the failing one that have not started are not run. |
| `traverseList` | `options: ParallelOptions`<br>`switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 list`<br>`-> Returns<'TSuccess2 list,'TMessage>` | `options`: Degree of parallelism and cancellation.<br>`switchFunction`: A thread-safe function from an item to a `Returns`.<br>`inputs`: The items. | The same result as `Returns.traverseList`. | List version of `traverseArray`. |
| `traverseListFailFast` | `options: ParallelOptions`<br>`switchFunction: ('TSuccess1`<br>`-> Returns<'TSuccess2,'TMessage>)`<br>`inputs: 'TSuccess1 list`<br>`-> Returns<'TSuccess2 list,'TMessage>` | `options`: Degree of parallelism and cancellation.<br>`switchFunction`: A thread-safe function from an item to a `Returns`.<br>`inputs`: The items. | The same result as `Returns.traverseListFailFast`. | List version of `traverseArrayFailFast`. |

### `ReturnsTask`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `ofReturns` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> Task<Returns<'TSuccess,'TMessage>>` | `returns`: The value to wrap. | A task already completed with `returns`. | Wraps an existing `Returns` into a completed task. |
| `ofTask` | `source: Task<'TSuccess>`<br>`-> Task<Returns<'TSuccess,'TMessage>>` | `source`: The task producing a plain value. | A task of a Success of the value. | Turns the result of a task into a warning-free Success (an exception still faults the task). |
| `bind` | `switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`source: Task<Returns<'TSuccess1,'TMessage>>`<br>`-> Task<Returns<'TSuccess2,'TMessage>>` | `switchFunction`: The asynchronous next step.<br>`source`: The task of the first step. | A task of the bound result. When steps that all complete synchronously nest deeply (recursive `return!`) and the stack runs short, the chain continues on a thread-pool thread instead of overflowing the stack. | Asynchronous `Returns.bind`: the continuation runs only if the first step is a Success; its warnings are merged exactly as `Returns.bind` does. |
| `map` | `mapping: ('TSuccess1 -> 'TSuccess2)`<br>`source: Task<Returns<'TSuccess1,'TMessage>>`<br>`-> Task<Returns<'TSuccess2,'TMessage>>` | `mapping`: The function applied to the Success value.<br>`source`: The task of the input. | A task of the mapped result. | Asynchronous `Returns.map`. |
| `map2` | `mapping: ('TSuccess1`<br>`-> 'TSuccess2`<br>`-> 'TSuccess3)`<br>`source1: Task<Returns<'TSuccess1,'TMessage>>`<br>`source2: Task<Returns<'TSuccess2,'TMessage>>`<br>`-> Task<Returns<'TSuccess3,'TMessage>>` | `mapping`: The function applied to both Success values.<br>`source1`: The first branch.<br>`source2`: The second branch. | A task of the combined result. | Asynchronous `Returns.map2` with both branches running CONCURRENTLY (the tasks are already started when passed in); errors of both are accumulated. |
| `tryCatchWith` | `mapError: (exn -> 'TMessage)`<br>`operation: ('TInput -> Task<'TSuccess>)`<br>`input: 'TInput`<br>`-> Task<Returns<'TSuccess,'TMessage>>` | `mapError`: Converts the exception into the error message type (for example `string` via `fun e -> e.Message`).<br>`operation`: The asynchronous function to run.<br>`input`: Its argument. | A task of a Success of the result, or of a Failure with the mapped exception. | Runs an asynchronous function and turns an exception it throws (synchronously or inside the task) into a `Failure` holding `mapError` of that exception: the asynchronous counterpart of `Returns.tryCatch`, for the boundary with I/O (`HttpClient`, a database, a file). |
| `tryCatch` | `operation: ('TInput -> Task<'TSuccess>)`<br>`input: 'TInput`<br>`-> Task<Returns<'TSuccess,exn>>` | `operation`: The asynchronous function to run.<br>`input`: Its argument. | A task of a Success of the result, or of a Failure with the exception. | Like `tryCatchWith`, keeping the exception itself as the error (the asynchronous `Returns.tryCatch`). |
| `withTimeout` | `timeout: TimeSpan`<br>`onTimeout: ('TInput -> 'TMessage)`<br>`operation: ('TInput`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess,`<br>`'TMessage>>)`<br>`input: 'TInput`<br>`cancellationToken: CancellationToken`<br>`-> Task<Returns<'TSuccess,'TMessage>>` | `timeout`: The time limit of one call (more than zero).<br>`onTimeout`: Builds the error message of a timed-out call.<br>`operation`: The asynchronous operation, given its input and token.<br>`input`: The argument of the operation.<br>`cancellationToken`: The caller's token. | A task of the operation's result, or of a Failure when the time is up. | Gives each call of `operation` a time limit. The operation receives a token that is cancelled when the time is up (or when the caller cancels); if it then stops with `OperationCanceledException`, the result is a `Failure` holding `onTimeout` of the input. The shape composes with the `...Cancellable` traversals: `traverseArrayParallelCancellable 8 ct (withTimeout limit onTimeout fetch) ids`. |
| `retry` | `policy: RetryPolicy`<br>`shouldRetry: ('TMessage list -> bool)`<br>`operation: ('TInput`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess,`<br>`'TMessage>>)`<br>`input: 'TInput`<br>`cancellationToken: CancellationToken`<br>`-> Task<Returns<'TSuccess,'TMessage>>` | `policy`: Number of attempts and pauses (see `RetryPolicy`).<br>`shouldRetry`: Whether the errors of a Failure are worth another attempt.<br>`operation`: The asynchronous operation, given its input and token.<br>`input`: The argument of the operation.<br>`cancellationToken`: The caller's token. | A task of the first Success, or of the last Failure. | Runs `operation` again while it returns a `Failure` that `shouldRetry` accepts, up to `policy.MaxAttempts` attempts, pausing between them with exponential backoff (no thread is blocked). |
| `traverseArray` | `switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `switchFunction`: The asynchronous function applied to each item.<br>`inputs`: The items. | A task of a Success of the values, or of a Failure with every error in order. | Sequential asynchronous traversal: items are processed one after the other and ALL failures are accumulated, like `Returns.traverseArray`. |
| `traverseArrayFailFast` | `switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `switchFunction`: The asynchronous function applied to each item.<br>`inputs`: The items. | A task of a Success of the values, or of the first Failure with the warnings collected before it. | Sequential asynchronous traversal that stops at the first Failure (later items are not visited), like `Returns.traverseArrayFailFast`. |
| `traverseArrayParallel` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: Stops starting new items; the call raises `OperationCanceledException` after the running ones finish.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item.<br>`inputs`: The items. | A task of a Success of the values, or of a Failure with every error in order. | Bounded-parallel asynchronous traversal accumulating ALL failures: at most `maxDegreeOfParallelism` items run at once. Same result as `traverseArray` (messages in input order), and an exception from the function is the one of the LOWEST index. |
| `traverseArrayParallelFailFast` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: Stops starting new items.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item.<br>`inputs`: The items. | A task of a Success of the values, or of the first Failure with the warnings collected before it. | Bounded-parallel asynchronous traversal that stops at the first Failure BY INDEX (not by completion time): items above it that have not started are not run, and the result equals `traverseArrayFailFast`. |
| `traverseArrayParallelCancellable` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: The caller's token; it is linked to each item's token.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item, given its token.<br>`inputs`: The items. | The same result as `traverseArrayParallel`. | Like `traverseArrayParallel`, but the function receives a `CancellationToken` that is cancelled when its result can no longer matter: the caller cancelled, or an item with a LOWER index has raised an exception. Pass the token to the I/O calls (`HttpClient`, database, `Task.Delay`, ...) so they stop early. Items below the deciding index are never cancelled, so the result stays deterministic. |
| `traverseArrayParallelCancellableFailFast` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 array`<br>`-> Task<Returns<'TSuccess2 array,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: The caller's token; it is linked to each item's token.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item, given its token.<br>`inputs`: The items. | The same result as `traverseArrayParallelFailFast`. | Like `traverseArrayParallelFailFast`, but the function receives a `CancellationToken` that is cancelled as soon as an item with a LOWER index fails (or raises), so the residual work of the items above it is interrupted instead of running to completion. Items below the deciding index are never cancelled, so the result equals `traverseArrayFailFast`. |
| `traverseListParallelCancellable` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: The caller's token.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item, given its token.<br>`inputs`: The items. | The same result as `Returns.traverseList`. | List version of `traverseArrayParallelCancellable`. |
| `traverseListParallelCancellableFailFast` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> CancellationToken`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: The caller's token.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item, given its token.<br>`inputs`: The items. | The same result as `Returns.traverseListFailFast`. | List version of `traverseArrayParallelCancellableFailFast`. |
| `traverseList` | `switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `switchFunction`: The asynchronous function applied to each item.<br>`inputs`: The items. | A task of the same result as `Returns.traverseList`. | List version of `traverseArray`. |
| `traverseListFailFast` | `switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `switchFunction`: The asynchronous function applied to each item.<br>`inputs`: The items. | A task of the same result as `Returns.traverseListFailFast`. | List version of `traverseArrayFailFast`. |
| `traverseListParallel` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: Stops starting new items.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item.<br>`inputs`: The items. | A task of the same result as `Returns.traverseList`. | List version of `traverseArrayParallel`. |
| `traverseListParallelFailFast` | `maxDegreeOfParallelism: int`<br>`cancellationToken: CancellationToken`<br>`switchFunction: ('TSuccess1`<br>`-> Task<Returns<'TSuccess2,`<br>`'TMessage>>)`<br>`inputs: 'TSuccess1 list`<br>`-> Task<Returns<'TSuccess2 list,'TMessage>>` | `maxDegreeOfParallelism`: How many items may run at the same time (at least 1).<br>`cancellationToken`: Stops starting new items.<br>`switchFunction`: The asynchronous, thread-safe function applied to each item.<br>`inputs`: The items. | A task of the same result as `Returns.traverseListFailFast`. | List version of `traverseArrayParallelFailFast`. |

### `Testing`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `getOrFail` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `returns`: The `Returns` (result) under test. | The Success value. | Unwraps the value of a Success (ignoring its warnings), or fails the test with every error message rendered. |
| `getWithWarnings` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess * 'TMessage list` | `returns`: The `Returns` (result) under test. | The Success value and its (possibly empty) warning list. | Unwraps a Success, returning its value together with its warnings, or fails the test with every error message rendered. |
| `expectFailure` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TMessage list` | `returns`: The `Returns` (result) under test. | The error messages of the Failure. | Asserts that the input is a Failure and returns its error messages. |
| `expectFailureMatching` | `predicate: ('TMessage -> bool)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> unit` | `predicate`: The condition at least one error message must satisfy.<br>`returns`: The `Returns` (result) under test. | Unit when the assertion holds. | Asserts that the input is a Failure carrying at least one error message that matches the predicate. |
| `expectWarningMatching` | `predicate: ('TMessage -> bool)`<br>`returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `predicate`: The condition at least one warning must satisfy.<br>`returns`: The `Returns` (result) under test. | The Success value. | Asserts that the input is a Success carrying at least one warning that matches the predicate, and returns its value. |
| `expectNoWarnings` | `returns: Returns<'TSuccess,'TMessage>`<br>`-> 'TSuccess` | `returns`: The `Returns` (result) under test. | The Success value. | Asserts that the input is a Success with no warnings at all, and returns its value. |

### `Validation`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `valid` | `Returns<unit,ValidationItem>` | none | A Success without warnings. | The successful validation, shared so that a valid check allocates nothing. Return it from your own validators. |
| `sameValue` | `a: 'a`<br>`b: 'a`<br>`-> bool when 'a: equality` | `a`: The first value.<br>`b`: The second value. | Whether they are the same value. For any type but a float, `a <> a` is false, so this is plain equality. | Equality for validators: structural equality, except that a floating-point NaN equals a NaN (IEEE says it does not, which would let `isNotEqualTo nan` accept a NaN and make `isEqualTo nan` reject one). |
| `isEqualTo` | `comparisonValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: equality` | `comparisonValue`: The value the property must equal. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value equals `comparisonValue`. A NaN equals a NaN. |
| `isNotEqualTo` | `comparisonValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: equality` | `comparisonValue`: The value the property must not equal. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value does NOT equal `comparisonValue`. A NaN equals a NaN, so `isNotEqualTo nan` rejects a NaN. |
| `isNotNull` | `propertyName: string`<br>`value: 'a`<br>`-> Returns<unit,ValidationItem> when 'a: null` | `propertyName`: The name/path of the property being validated (supplied by the CE plumbing).<br>`value`: The property value to check. | a Success when the rule holds, otherwise a Failure with the property name and an error code. | Validator that succeeds only if the property value is not `null`. |
| `isGreaterThanOrEqualTo` | `minValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: comparison` | `minValue`: The inclusive minimum allowed value. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value is greater than or equal to `minValue`. |
| `isGreaterThan` | `minValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: comparison` | `minValue`: The exclusive minimum allowed value. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value is strictly greater than `minValue`. |
| `isLessThanOrEqualTo` | `maxValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: comparison` | `maxValue`: The inclusive maximum allowed value. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value is less than or equal to `maxValue`. |
| `isLessThan` | `lessThanValue: 'a`<br>`-> (string`<br>`-> 'a`<br>`-> Returns<unit,ValidationItem>) when 'a: comparison` | `lessThanValue`: The exclusive maximum allowed value. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Creates a validator that succeeds only if the property value is strictly less than `lessThanValue`. |
| `isNotEmpty` | `propertyName: string`<br>`value: 'item seq`<br>`-> Returns<unit,ValidationItem>` | `propertyName`: Property reported in the error.<br>`value`: The value to check. | Ok, or Errors with code isNotEmpty. | Validates that a sequence or string is neither null nor empty. |
| `isEmpty` | `propertyName: string`<br>`value: 'item seq`<br>`-> Returns<unit,ValidationItem>` | `propertyName`: The name/path of the property being validated (supplied by the CE plumbing).<br>`value`: The sequence to check. | a Success when the rule holds, otherwise a Failure with the property name and an error code. | Validator that succeeds only if the sequence (this also applies to strings) is `null` or empty. |
| `eachItemWith` | `validatorFunc: ('validatorTargetType`<br>`-> Returns<unit,ValidationItem>)`<br>`-> (string`<br>`-> 'validatorTargetType seq`<br>`-> Returns<unit,ValidationItem>)` | `validatorFunc`: The validator to apply to each item in the sequence. | A `string -> seq<'a> -> Returns<unit, ValidationItem>` validator function (property name, then sequence). | Creates a validator that runs `validatorFunc` against every element of a sequence property, aggregating all per-item failures with their property path prefixed by the item's index (e.g. `"Items.[2].Sku"`). A `null` sequence is a failure (error code `eachItemWith`). |
| `hasLengthOf` | `length: int`<br>`-> (string`<br>`-> 'a seq`<br>`-> Returns<unit,ValidationItem>)` | `length`: The required element count. | A `string -> seq<'a> -> Returns<unit, ValidationItem>` validator function (property name, then sequence). | Creates a validator that succeeds only if the sequence has exactly `length` elements. |
| `hasMinLengthOf` | `length: int`<br>`-> (string`<br>`-> 'a seq`<br>`-> Returns<unit,ValidationItem>)` | `length`: The minimum required element count. | A `string -> seq<'a> -> Returns<unit, ValidationItem>` validator function (property name, then sequence). | Creates a validator that succeeds only if the sequence has at least `length` elements. |
| `hasMaxLengthOf` | `length: int`<br>`-> (string`<br>`-> 'a seq`<br>`-> Returns<unit,ValidationItem>)` | `length`: The maximum allowed element count. | A `string -> seq<'a> -> Returns<unit, ValidationItem>` validator function (property name, then sequence). | Creates a validator that succeeds only if the sequence has at most `length` elements. |
| `isNotEmptyOrWhitespace` | `propertyName: string`<br>`value: string`<br>`-> Returns<unit,ValidationItem>` | `propertyName`: The name/path of the property being validated (supplied by the CE plumbing).<br>`value`: The string to check. | a Success when the rule holds, otherwise a Failure with the property name and an error code. | Validator that succeeds only if the string is neither `null`, empty, nor made up entirely of whitespace. |
| `withFunction` | `validatorFunc: ('validatorTargetType`<br>`-> Returns<unit,ValidationItem>)`<br>`-> ('a`<br>`-> 'validatorTargetType`<br>`-> Returns<unit,ValidationItem>)` | `validatorFunc`: The custom validation logic to run against the property's value. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property name, then value). | Adapts an arbitrary custom validator function (that ignores the property name) into the standard `string -> 'a -> Returns<unit, ValidationItem>` validator shape expected by the CE. |
| `withValidatorWhen` | `predicate: ('validatorTargetType -> bool)`<br>`validatorFunc: ('validatorTargetType`<br>`-> Returns<unit,ValidationItem>)`<br>`-> (string`<br>`-> 'validatorTargetType`<br>`-> Returns<unit,ValidationItem>)` | `predicate`: Condition gating whether the nested validator runs at all.<br>`validatorFunc`: The nested validator to run when the predicate holds. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property path, then value). | Creates a sub-validator that only runs a nested validator when `predicate` holds for the value; otherwise it is treated as a pass. Resulting errors have their property path prefixed with the current property path. |
| `withValidator` | `validatorFunc: ('validatorTargetType`<br>`-> Returns<unit,ValidationItem>)`<br>`-> (string`<br>`-> 'validatorTargetType`<br>`-> Returns<unit,ValidationItem>)` | `validatorFunc`: The nested validator to run. | A `string -> 'a -> Returns<unit, ValidationItem>` validator function (property path, then value). | Creates a sub-validator that unconditionally runs a nested validator (typically for a child record property), prefixing any resulting errors' property paths with the current property path. |
| `createValidatorFor` | `unit`<br>`-> ValidatorBuilder<'targetType>` | none | A fresh `ValidatorBuilder<'targetType>` ready to accept `validate`/... declarations. | Entry point of the validation DSL: creates a new `ValidatorBuilder<'targetType>` computation expression used to declare per-property validators for `'targetType`, e.g. `createValidatorFor<Person>() { validate (fun p -> p.Name) [isNotEmptyOrWhitespace] }`. |
| `toAsync` | `validator: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>)`<br>`propertyName: string`<br>`value: 'propertyType`<br>`-> Task<Returns<unit,ValidationItem>>` | `validator`: A synchronous validator, e.g. `isNotEmpty`.<br>`propertyName`: The property reported in the errors.<br>`value`: The value to validate. | The same validator returning a completed task. | Lifts a synchronous property validator (`string -> 'a -> Returns<unit, ValidationItem>`) to the asynchronous shape, so the two kinds can share one list. |
| `satisfiesAsync` | `errorCode: string`<br>`message: string`<br>`predicate: ('propertyType -> Task<bool>)`<br>`propertyName: string`<br>`value: 'propertyType`<br>`-> Task<Returns<unit,ValidationItem>>` | `errorCode`: The machine-readable code of the failure.<br>`message`: The human-readable message of the failure.<br>`predicate`: The asynchronous check; `true` means valid.<br>`propertyName`: The property reported in the errors.<br>`value`: The value to validate. | A `string -> 'a -> Task<Returns<unit, ValidationItem>>` validator (property name, then value). | Builds an asynchronous property validator from an asynchronous predicate (e.g. "is this e-mail free?"): the validation passes when the predicate yields `true`, and fails with the given message and error code otherwise. |
| `satisfiesAsyncCt` | `errorCode: string`<br>`message: string`<br>`predicate: ('propertyType`<br>`-> CancellationToken`<br>`-> Task<bool>)`<br>`propertyName: string`<br>`value: 'propertyType`<br>`token: CancellationToken`<br>`-> Task<Returns<unit,ValidationItem>>` | `errorCode`: The machine-readable code of the failure.<br>`message`: The human-readable message of the failure.<br>`predicate`: The asynchronous check, given the value and the token; `true` means valid.<br>`propertyName`: The property reported in the errors.<br>`value`: The value to validate.<br>`token`: The cancellation token of the run. | A `string -> 'a -> CancellationToken -> Task<Returns<unit, ValidationItem>>` validator. | Builds an asynchronous property validator from an asynchronous predicate that receives the cancellation token (pass it to the I/O call, e.g. `http.GetAsync(url, token)`), for use in the `...Ct` operations (`validateAsyncCt`, `validateRequiredAsyncCt`, ...). |
| `withAsyncValidator` | `validatorFunc: AsyncValidator<'validatorTargetType>`<br>`propertyPath: string`<br>`value: 'validatorTargetType`<br>`-> Task<Returns<unit,ValidationItem>>` | `validatorFunc`: The nested asynchronous validator.<br>`propertyPath`: Property path of the child, prefixed to its errors.<br>`value`: The value to validate. | A `string -> 'a -> Task<Returns<unit, ValidationItem>>` validator (property path, then value). | Runs a nested ASYNCHRONOUS validator (built with `createAsyncValidatorFor`) on a child value, prefixing the property path of every error with the current path (`"Address.City"`); a `null` child is reported under the child's own path. For use inside `validateAsync` / `validateRequiredAsync` ... |
| `withAsyncValidatorWhen` | `predicate: ('validatorTargetType -> bool)`<br>`validatorFunc: AsyncValidator<'validatorTargetType>`<br>`propertyPath: string`<br>`value: 'validatorTargetType`<br>`-> Task<Returns<unit,ValidationItem>>` | `predicate`: Condition gating the nested validator.<br>`validatorFunc`: The nested asynchronous validator.<br>`propertyPath`: Property path of the child, prefixed to its errors.<br>`value`: The value to validate. | A `string -> 'a -> Task<Returns<unit, ValidationItem>>` validator (property path, then value). | Like `withAsyncValidator`, but the nested validator runs only when `predicate` holds for the value (otherwise it is a pass and nothing is started). |
| `withAsyncValidatorCt` | `validatorFunc: AsyncValidator<'validatorTargetType>`<br>`propertyPath: string`<br>`value: 'validatorTargetType`<br>`token: CancellationToken`<br>`-> Task<Returns<unit,ValidationItem>>` | `validatorFunc`: The nested asynchronous validator.<br>`propertyPath`: Property path of the child, prefixed to its errors.<br>`value`: The value to validate.<br>`token`: The cancellation token of the run. | A token-aware validator (property path, value, token). | Like `withAsyncValidator`, but the nested validator receives the `CancellationToken` of the run, so cancelling the parent also interrupts the nested checks. For use inside `validateAsyncCt` / `validateRequiredAsyncCt` ... |
| `withAsyncValidatorWhenCt` | `predicate: ('validatorTargetType -> bool)`<br>`validatorFunc: AsyncValidator<'validatorTargetType>`<br>`propertyPath: string`<br>`value: 'validatorTargetType`<br>`token: CancellationToken`<br>`-> Task<Returns<unit,ValidationItem>>` | `predicate`: Condition gating the nested validator.<br>`validatorFunc`: The nested asynchronous validator.<br>`propertyPath`: Property path of the child, prefixed to its errors.<br>`value`: The value to validate.<br>`token`: The cancellation token of the run. | A token-aware validator (property path, value, token). | Like `withAsyncValidatorCt`, but the nested validator runs only when `predicate` holds for the value. |
| `eachItemWithAsync` | `maxDegreeOfParallelism: int`<br>`validatorFunc: AsyncValidator<'validatorTargetType>`<br>`-> (string`<br>`-> 'validatorTargetType seq`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,ValidationItem>>)` | `maxDegreeOfParallelism`: How many items may be validated at the same time (at least 1).<br>`validatorFunc`: The asynchronous validator of one item (built with `createAsyncValidatorFor`). | A token-aware validator (property name, sequence, token). | Asynchronous counterpart of `eachItemWith`: runs the asynchronous validator `validatorFunc` on EVERY item of a sequence property, at most `maxDegreeOfParallelism` items at once, and reports every item's errors with the property path prefixed by the item's index (`"Items.[2].Sku"`), in item order (never in completion order). A `null` item is reported as `"Items.[2]"`. For use inside `validateAsyncCt` / `validateRequiredAsyncCt` ... |
| `createAsyncValidatorFor` | `unit`<br>`-> AsyncValidatorBuilder<'targetType>` | none | A fresh `AsyncValidatorBuilder`. | Entry point of the asynchronous validation DSL, with the default degree of parallelism (8 concurrent checks): `createAsyncValidatorFor<Person>() { validateAsync (fun p -> p.Email) [ satisfiesAsync "emailFree" "E-mail already used" isFree ] }`. |
| `createAsyncValidatorWith` | `maxDegreeOfParallelism: int`<br>`-> AsyncValidatorBuilder<'targetType>` | `maxDegreeOfParallelism`: How many checks may run at the same time (at least 1; 1 makes them run one after the other). | A fresh `AsyncValidatorBuilder`. | Like `createAsyncValidatorFor` with an explicit limit on concurrent checks. |

### `Validation.ValidatorBuilder`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `validate` | `config: PropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`propertyGetter`: Quoted expression selecting the property to validate.<br>`validatorFunctions`: The validators to run against the selected property's value. | The declarations so far, followed by the new rule. | Declares one or more validators for a property, unconditionally run for every record instance. |
| `validateRequired` | `config: PropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The validators to run against the unwrapped value when present. | The declarations so far, followed by the new rule. | Declares one or more validators for a required (`option`-typed) property: missing (`None`) is itself reported as a failure, and the validators run against the value only when present. |
| `validateRequiredWhen` | `config: PropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`predicate`: Record-level condition gating whether this property's validators run at all.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The validators to run against the unwrapped value when present. | The declarations so far, followed by the new rule. | Conditional variant of `validateRequired`: the required-option validators only run (and `None` is only treated as a failure) when the given record-level predicate holds. |
| `validateSingleCaseUnion` | `config: PropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> 'propertyType)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Extracts the underlying primitive value out of the single-case union.<br>`validatorFunctions`: The validators to run against the unwrapped value. | The declarations so far, followed by the new rule. | Declares one or more validators for a property wrapped in a single-case union, unwrapping it to its underlying primitive value before validating. |
| `validateUnion` | `config: PropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> MatchResult<'propertyType>)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Attempts to unwrap the relevant case; returns `Ignore` when it doesn't apply.<br>`validatorFunctions`: The validators to run against the unwrapped value. | The declarations so far, followed by the new rule. | Declares one or more validators for a property wrapped in a multi-case union, unwrapping it (when the case matches) before validating; when the union case doesn't match, validation is skipped for this property. |
| `validateUnrequired` | `config: PropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The validators to run against the unwrapped value when present. | The declarations so far, followed by the new rule. | Declares one or more validators for an optional (`option`-typed) property: missing (`None`) is treated as a pass, and the validators run against the value only when present. |
| `validateUnrequiredWhen` | `config: PropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`predicate`: Record-level condition gating whether this property's validators run at all.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The validators to run against the unwrapped value when present. | The declarations so far, followed by the new rule. | Conditional variant of `validateUnrequired`: the optional-option validators only run when the given record-level predicate holds. |
| `validateWhen` | `config: PropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> PropertyValidatorConfig list` | `config`: The validator declarations accumulated so far.<br>`predicate`: Record-level condition gating whether this property's validators run at all.<br>`propertyGetter`: Quoted expression selecting the property to validate.<br>`validatorFunctions`: The validators to run against the selected property's value. | The declarations so far, followed by the new rule. | Declares one or more validators for a property that only run when the given record-level predicate holds. |

### `Validation.AsyncValidatorBuilder`

| Function | Signature | Input | Output | Purpose |
| --- | --- | --- | --- | --- |
| `validate` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The synchronous validators to run on the property's value. | The declarations so far, followed by the new rule. | Declares synchronous validators for a property, always run. |
| `validateAsync` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The asynchronous validators (see `satisfiesAsync`, `toAsync`). | The declarations so far, followed by the new rule. | Declares asynchronous validators for a property, always run (concurrently with the other declared checks). |
| `validateAsyncCt` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The token-aware asynchronous validators. | The declarations so far, followed by the new rule. | Like `validateAsync`, but each validator also receives the `CancellationToken` of the run (see `satisfiesAsyncCt`). |
| `validateAsyncWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Declares asynchronous validators for a property, run only when the record satisfies `predicate` (otherwise not even started). |
| `validateAsyncWhenCt` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The token-aware asynchronous validators. | The declarations so far, followed by the new rule. | Like `validateAsyncWhen`, with token-aware validators. |
| `validateRecord` | `config: AsyncPropertyValidatorConfig list`<br>`validator: ('targetType`<br>`-> Returns<unit,ValidationItem>)`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`validator`: The record-level check. | The declarations so far, followed by the new rule. | Declares a synchronous check on the WHOLE record (e.g. a validator built with `createValidatorFor`, or a cross-field rule). |
| `validateRecordAsync` | `config: AsyncPropertyValidatorConfig list`<br>`validator: ('targetType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>)`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`validator`: The asynchronous record-level check. | The declarations so far, followed by the new rule. | Declares an asynchronous check on the WHOLE record (e.g. uniqueness against a database). |
| `validateRecordAsyncCt` | `config: AsyncPropertyValidatorConfig list`<br>`validator: ('targetType`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>)`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`validator`: The token-aware record-level check. | The declarations so far, followed by the new rule. | Like `validateRecordAsync`: an asynchronous check on the WHOLE record that receives the `CancellationToken` of the run. |
| `validateRequired` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Synchronous validators for a required (`option`) property: `None` is itself a failure; the validators run on the value when present. |
| `validateRequiredAsync` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Asynchronous validators for a required (`option`) property: `None` is itself a failure and the checks are not started. |
| `validateRequiredAsyncCt` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the `option` property.<br>`validatorFunctions`: The token-aware asynchronous validators. | The declarations so far, followed by the new rule. | Like `validateRequiredAsync`, with token-aware validators. |
| `validateRequiredAsyncWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Conditional variant of `validateRequiredAsync`. |
| `validateRequiredWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Conditional variant of `validateRequired`. |
| `validateSingleCaseUnion` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> 'propertyType)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Extracts the underlying value.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Synchronous validators for a property wrapped in a single-case union, unwrapped before validating. |
| `validateSingleCaseUnionAsync` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> 'propertyType)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Extracts the underlying value.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Asynchronous validators for a property wrapped in a single-case union, unwrapped before validating. |
| `validateUnion` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> MatchResult<'propertyType>)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Attempts to unwrap the relevant case.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Synchronous validators for a property wrapped in a multi-case union: validated only when the case matches (`Unwrapped`), skipped on `Ignore`. |
| `validateUnionAsync` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'wrappedPropertyType>>`<br>`unwrapper: ('wrappedPropertyType`<br>`-> MatchResult<'propertyType>)`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the wrapped property.<br>`unwrapper`: Attempts to unwrap the relevant case.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Asynchronous validators for a property wrapped in a multi-case union: started only when the case matches. |
| `validateUnrequired` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Synchronous validators for an optional (`option`) property: `None` passes; the validators run on the value when present. |
| `validateUnrequiredAsync` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Asynchronous validators for an optional (`option`) property: `None` passes and the checks are not started. |
| `validateUnrequiredAsyncCt` | `config: AsyncPropertyValidatorConfig list`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> CancellationToken`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`propertyGetter`: Quoted expression selecting the `option` property.<br>`validatorFunctions`: The token-aware asynchronous validators. | The declarations so far, followed by the new rule. | Like `validateUnrequiredAsync`, with token-aware validators. |
| `validateUnrequiredAsyncWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Task<Returns<unit,`<br>`ValidationItem>>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The asynchronous validators. | The declarations so far, followed by the new rule. | Conditional variant of `validateUnrequiredAsync`. |
| `validateUnrequiredWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType option>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,`<br>`ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the optional property.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Conditional variant of `validateUnrequired`. |
| `validateWhen` | `config: AsyncPropertyValidatorConfig list`<br>`predicate: ('targetType -> bool)`<br>`propertyGetter: Expression<Func<'targetType,`<br>`'propertyType>>`<br>`validatorFunctions: (string`<br>`-> 'propertyType`<br>`-> Returns<unit,ValidationItem>) list`<br>`-> AsyncPropertyValidatorConfig list` | `config`: The declarations so far.<br>`predicate`: Whether the validators apply to the record.<br>`propertyGetter`: Quoted expression selecting the property.<br>`validatorFunctions`: The synchronous validators. | The declarations so far, followed by the new rule. | Declares synchronous validators for a property, run only when the record satisfies `predicate`. |

<!-- reference:end -->
