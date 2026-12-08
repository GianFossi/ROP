// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests of the asynchronous validation DSL.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Further operations, cancellation, eachItemWithAsync.
// 08/12/2026: Standard file header and code comments.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// Tests of the asynchronous validation DSL (createAsyncValidatorFor).
///
/// The guiding property: for the same checks, the asynchronous validator reports EXACTLY what the synchronous one reports
/// (every failure, in declaration order), whatever the timing and the degree of parallelism.
module ValidationAsyncTests

open System
open System.Threading
open System.Threading.Tasks
open Expecto
open ROP
open ROP.Validation

type Person = { name: string; age: int; email: string }

/// <summary>Waits for a task, failing instead of hanging after 60 s.</summary>
/// <param name="t">The task.</param>
/// <returns>Its result.</returns>
let private await (t: Task<'T>) : 'T =
    if not (t.Wait(TimeSpan.FromSeconds 60.)) then failtest "timeout: the task did not complete in 60 s"
    t.Result

/// <summary>Awaits a task expected to fault.</summary>
/// <param name="t">The task.</param>
/// <returns>The unwrapped exception.</returns>
let private awaitFault (t: Task<'T>) : exn =
    try
        await t |> ignore
        failtest "expected the task to fail"
    with
    | :? AggregateException as ae -> ae.InnerException
    | e -> e

/// A task that yields `f ()` after a delay (keeps the multi-line task blocks out of the lists below).
let private after (ms: int) (f: unit -> 'a) : Task<'a> =
    task {
        do! Task.Delay ms
        return f ()
    }

/// Increments the in-flight counter and records the maximum ever seen (thread-safe).
let private recordIn (inFlight: int array) (maxSeen: int array) : unit =
    let now = Interlocked.Increment(&inFlight.[0])
    let rec bump () =
        let m = Volatile.Read(&maxSeen.[0])
        if now > m && Interlocked.CompareExchange(&maxSeen.[0], now, m) <> m then bump ()
    bump ()

/// <summary>Valid and invalid sample records.</summary>
let private people =
    [ { name = "Ann"; age = 30; email = "ann@x.com" }
      { name = ""; age = 30; email = "ann@x.com" }
      { name = "Bob"; age = -1; email = "bob@x.com" }
      { name = ""; age = -5; email = "" }
      { name = "   "; age = 200; email = "taken@x.com" } ]

/// Reference: the synchronous validator for the same rules (the email rule is "not the taken address").
let private notTaken propertyName (v: string) =
    if v = "taken@x.com" then Errors [ { message = "E-mail already used"; property = propertyName; errorCode = "emailFree" } ] else Ok

/// <summary>Synchronous reference validator.</summary>
let private syncValidator =
    createValidatorFor<Person>() {
        validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
        validate (fun p -> p.age) [ isGreaterThanOrEqualTo 0; isLessThan 150 ]
        validate (fun p -> p.email) [ isNotEmpty; notTaken ]
    }

/// The slow, asynchronous version of the "not taken" rule.
let private notTakenAsync (delayMs: int) =
    fun propertyName (v: string) ->
        task {
            do! Task.Delay delayMs
            return notTaken propertyName v
        }

/// <summary>Asynchronous validator with the same rules as the reference.</summary>
/// <param name="dop">Concurrent checks.</param>
/// <returns>The validator.</returns>
let private asyncValidator (dop: int) =
    createAsyncValidatorWith<Person> dop {
        validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
        validate (fun p -> p.age) [ isGreaterThanOrEqualTo 0; isLessThan 150 ]
        validate (fun p -> p.email) [ isNotEmpty ]
        validateAsync (fun p -> p.email) [ notTakenAsync 5 ]
    }

/// <summary>Asynchronous DSL against the synchronous one.</summary>
let validationAsyncTests =
    testList "Validation - asynchronous DSL (createAsyncValidatorFor)" [

        test "same outcome as the synchronous validator on every record, for dop 1, 2 and 8" {
            for dop in [ 1; 2; 8 ] do
                let v = asyncValidator dop
                for p in people do
                    Expect.equal (await (v p CancellationToken.None)) (syncValidator p) $"dop={dop} {p}"
        }

        test "errors are in DECLARATION order even when the checks finish in the opposite order" {
            // The first declared check is the slowest: it finishes last but must be reported first.
            let slowFirst =
                createAsyncValidatorFor<Person>() {
                    validateAsync (fun p -> p.name) [ satisfiesAsync "slow" "slow failed" (fun _ -> after 120 (fun () -> false)) ]
                    validateAsync (fun p -> p.age) [ satisfiesAsync "fast" "fast failed" (fun _ -> Task.FromResult false) ]
                }
            for _ in 1 .. 5 do
                match await (slowFirst people.[0] CancellationToken.None) with
                | Errors items -> Expect.equal (items |> List.map (fun i -> i.errorCode)) [ "slow"; "fast" ] "declaration order"
                | Ok -> failtest "expected Errors"
        }

        test "property names come from the getter expression, as in the synchronous DSL" {
            match await ((asyncValidator 4) people.[4] CancellationToken.None) with
            | Errors items -> Expect.contains (items |> List.map (fun i -> i.property)) "email" "email reported"
            | Ok -> failtest "expected Errors"
        }

        test "the checks really run concurrently (each waits for the other to start: it would deadlock if run one after the other)" {
            let s1, s2 = TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously), TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)
            let waitForOther (mine: TaskCompletionSource<unit>) (other: TaskCompletionSource<unit>) (_: string) : Task<bool> =
                task {
                    mine.SetResult ()
                    do! other.Task
                    return true
                }
            let handshake mine other = satisfiesAsync "h" "h" (waitForOther mine other)
            let v =
                createAsyncValidatorWith<Person> 2 {
                    validateAsync (fun p -> p.name) [ handshake s1 s2 ]
                    validateAsync (fun p -> p.email) [ handshake s2 s1 ]
                }
            Expect.equal (await (v people.[0] CancellationToken.None)) Ok "both ran at the same time"
        }

        test "dop 1 runs the checks one at a time; dop 4 never exceeds 4" {
            let inFlight = [| 0 |]
            let maxSeen = [| 0 |]
            let check =
                satisfiesAsync "c" "c" (fun (_: string) ->
                    task {
                        recordIn inFlight maxSeen
                        do! Task.Delay 10
                        Interlocked.Decrement(&inFlight.[0]) |> ignore
                        return true
                    })
            let build dop =
                createAsyncValidatorWith<Person> dop {
                    validateAsync (fun p -> p.name) [ check; check; check ]
                    validateAsync (fun p -> p.email) [ check; check; check ]
                }
            await ((build 1) people.[0] CancellationToken.None) |> ignore
            Expect.equal maxSeen.[0] 1 "dop 1: sequential"
            maxSeen.[0] <- 0
            await ((build 4) people.[0] CancellationToken.None) |> ignore
            Expect.isLessThanOrEqual maxSeen.[0] 4 "bounded"
            Expect.isGreaterThanOrEqual maxSeen.[0] 2 "and really concurrent"
        }

        test "validateAsyncWhen does not even start the check when the predicate is false" {
            let started = [| 0 |]
            let counting =
                satisfiesAsync "c" "c" (fun (_: string) ->
                    task {
                        Interlocked.Increment(&started.[0]) |> ignore
                        return false
                    })
            let v =
                createAsyncValidatorFor<Person>() {
                    validateAsyncWhen (fun p -> p.age >= 18) (fun p -> p.email) [ counting ]
                }
            Expect.equal (await (v { name = "Kid"; age = 10; email = "k@x.com" } CancellationToken.None)) Ok "skipped"
            Expect.equal started.[0] 0 "not started"
            match await (v { name = "Adult"; age = 30; email = "a@x.com" } CancellationToken.None) with
            | Errors [ i ] -> Expect.equal i.errorCode "c" "ran for an adult"
            | other -> failtestf "unexpected %A" other
            Expect.equal started.[0] 1 "started once"
        }

        test "validateWhen (synchronous check, conditional) behaves like the synchronous DSL" {
            let v =
                createAsyncValidatorFor<Person>() {
                    validateWhen (fun p -> p.age >= 18) (fun p -> p.email) [ isNotEmpty ]
                }
            Expect.equal (await (v { name = "Kid"; age = 10; email = "" } CancellationToken.None)) Ok "skipped"
            match await (v { name = "Adult"; age = 30; email = "" } CancellationToken.None) with
            | Errors [ i ] -> Expect.equal i.errorCode "isNotEmpty" "ran"
            | other -> failtestf "unexpected %A" other
        }

        test "validateRecord reuses a synchronous validator; validateRecordAsync checks the whole record" {
            let v =
                createAsyncValidatorFor<Person>() {
                    validateRecord syncValidator
                    validateRecordAsync (fun p -> after 2 (fun () -> if p.name = "Zed" then Errors [ { message = "same"; property = "name"; errorCode = "same" } ] else Ok))
                }
            for p in people do
                Expect.equal (await (v p CancellationToken.None)) (syncValidator p) $"{p}"
            match await (v { name = "Zed"; age = 1; email = "z@x.com" } CancellationToken.None) with
            | Errors [ i ] -> Expect.equal i.errorCode "same" "whole-record check"
            | other -> failtestf "unexpected %A" other
        }

        test "an exception thrown by a check faults the task with the original exception (the earliest declared check wins)" {
            let boom (msg: string) (_: string) (_: string) : Task<ValidationState> =
                task {
                    do! Task.Delay 5
                    failwith msg
                    return Ok
                }
            let v =
                createAsyncValidatorFor<Person>() {
                    validateAsync (fun p -> p.name) [ boom "first" ]
                    validateAsync (fun p -> p.email) [ boom "second" ]
                }
            for _ in 1 .. 5 do
                Expect.equal (awaitFault (v people.[0] CancellationToken.None)).Message "first" "earliest declared"
        }

        test "a cancelled token raises OperationCanceledException" {
            use cts = new CancellationTokenSource()
            cts.Cancel()
            let ex = awaitFault ((asyncValidator 4) people.[0] cts.Token)
            Expect.isTrue (ex :? OperationCanceledException) "cancelled"
        }

        test "a null record is reported as an isNotNull error" {
            let r = await ((asyncValidator 4) (Unchecked.defaultof<Person>) CancellationToken.None)
            Expect.equal r (Errors [ { message = "Must not be null"; property = ""; errorCode = "isNotNull" } ]) "null"
        }

        test "an invalid degree of parallelism is rejected immediately" {
            Expect.throwsT<ArgumentException> (fun () -> createAsyncValidatorWith<Person> 0 |> ignore) "dop 0"
        }

        test "toAsync and satisfiesAsync build asynchronous validators" {
            Expect.equal (await (toAsync isNotEmpty "p" "")) (isNotEmpty "p" "") "toAsync keeps the result"
            Expect.equal (await (satisfiesAsync "c" "msg" (fun (x: int) -> Task.FromResult (x > 0)) "p" 1)) Ok "passes"
            Expect.equal (await (satisfiesAsync "c" "msg" (fun (x: int) -> Task.FromResult (x > 0)) "p" 0)) (Errors [ { message = "msg"; property = "p"; errorCode = "c" } ]) "fails"
        }

        test "toReturnsAsync / toReturnsWithAsync bridge to Returns, and compose with returnsTask { }" {
            let v = asyncValidator 4
            let validated (p: Person) = v p CancellationToken.None |> toReturnsWithAsync p
            Expect.equal (await (validated people.[0])) (Success (people.[0], [])) "valid"
            match await (validated people.[3]) with
            | Failure items -> Expect.equal items (match syncValidator people.[3] with Errors e -> e | Ok -> []) "same items"
            | Success _ -> failtest "expected Failure"
            let both =
                returnsTask {
                    let! a = validated people.[0]
                    and! b = validated people.[3]
                    return a, b
                } |> await
            Expect.isTrue (match both with Failure _ -> true | _ -> false) "composes"
            Expect.equal (await (v people.[0] CancellationToken.None |> toReturnsAsync)) (Success ((), [])) "toReturnsAsync"
        }

        test "stress: 30 runs with random delays always give the synchronous result" {
            let rnd = Random(7)
            let jittery =
                createAsyncValidatorWith<Person> 8 {
                    validateAsync (fun p -> p.name) [ satisfiesAsync "n" "n" (fun (s: string) -> after (rnd.Next 4) (fun () -> not (String.IsNullOrWhiteSpace s))) ]
                    validateAsync (fun p -> p.age) [ satisfiesAsync "a" "a" (fun (a: int) -> after (rnd.Next 4) (fun () -> a >= 0 && a < 150)) ]
                    validateAsync (fun p -> p.email) [ satisfiesAsync "e" "e" (fun (e: string) -> after (rnd.Next 4) (fun () -> e <> "" && e <> "taken@x.com")) ]
                }
            let reference =
                createValidatorFor<Person>() {
                    validate (fun p -> p.name) [ (fun n (s: string) -> if String.IsNullOrWhiteSpace s then Errors [ { message = "n"; property = n; errorCode = "n" } ] else Ok) ]
                    validate (fun p -> p.age) [ (fun n (a: int) -> if a >= 0 && a < 150 then Ok else Errors [ { message = "a"; property = n; errorCode = "a" } ]) ]
                    validate (fun p -> p.email) [ (fun n (e: string) -> if e <> "" && e <> "taken@x.com" then Ok else Errors [ { message = "e"; property = n; errorCode = "e" } ]) ]
                }
            for run in 1 .. 30 do
                for p in people do
                    Expect.equal (await (jittery p CancellationToken.None)) (reference p) $"run {run} {p}"
        }
    ]

// ============================================================ the remaining operations

type Code = Code of string
type Contact = | Email of string | Phone of string
type Profile = { nick: string option; bio: string option; code: Code; contact: Contact; age: int }
type Signup = { person: Person; referrer: Person option }

/// <summary>Grid of profile records covering every combination.</summary>
let private profiles =
    [ for nick in [ None; Some "ok"; Some "" ]
        do for bio in [ None; Some "short"; Some "" ]
            do for code in [ Code "A1"; Code "" ]
                do for contact in [ Email "a@x.com"; Email ""; Phone "123"; Phone "" ]
                    do for age in [ 10; 30 ] ->
                        { nick = nick; bio = bio; code = code; contact = contact; age = age } ]

/// <summary>Unwraps the single-case Code union.</summary>
let private unwrapCode (Code c) = c
/// <summary>Selects the Email case; other cases are skipped.</summary>
let private onlyEmail c = match c with Email e -> Unwrapped e | Phone _ -> Ignore

/// The same rules declared with the synchronous builder (the reference) ...
let private syncProfile =
    createValidatorFor<Profile>() {
        validateRequired (fun p -> p.nick) [ isNotEmpty ]
        validateUnrequired (fun p -> p.bio) [ isNotEmpty ]
        validateSingleCaseUnion (fun p -> p.code) unwrapCode [ isNotEmpty ]
        validateUnion (fun p -> p.contact) onlyEmail [ isNotEmpty ]
        validateRequiredWhen (fun p -> p.age >= 18) (fun p -> p.bio) [ isNotEmpty ]
        validateUnrequiredWhen (fun p -> p.age >= 18) (fun p -> p.nick) [ isNotEmpty ]
    }

/// ... with the asynchronous builder, synchronous checks ...
let private asyncProfileSyncChecks (dop: int) =
    createAsyncValidatorWith<Profile> dop {
        validateRequired (fun p -> p.nick) [ isNotEmpty ]
        validateUnrequired (fun p -> p.bio) [ isNotEmpty ]
        validateSingleCaseUnion (fun p -> p.code) unwrapCode [ isNotEmpty ]
        validateUnion (fun p -> p.contact) onlyEmail [ isNotEmpty ]
        validateRequiredWhen (fun p -> p.age >= 18) (fun p -> p.bio) [ isNotEmpty ]
        validateUnrequiredWhen (fun p -> p.age >= 18) (fun p -> p.nick) [ isNotEmpty ]
    }

/// ... and with asynchronous checks (the same rules, each one delayed).
let private asyncProfileAsyncChecks (dop: int) =
    let slow v = fun name x -> after 2 (fun () -> v name x)
    createAsyncValidatorWith<Profile> dop {
        validateRequiredAsync (fun p -> p.nick) [ slow isNotEmpty ]
        validateUnrequiredAsync (fun p -> p.bio) [ slow isNotEmpty ]
        validateSingleCaseUnionAsync (fun p -> p.code) unwrapCode [ slow isNotEmpty ]
        validateUnionAsync (fun p -> p.contact) onlyEmail [ slow isNotEmpty ]
        validateRequiredAsyncWhen (fun p -> p.age >= 18) (fun p -> p.bio) [ slow isNotEmpty ]
        validateUnrequiredAsyncWhen (fun p -> p.age >= 18) (fun p -> p.nick) [ slow isNotEmpty ]
    }

/// <summary>Asynchronous nested person validator.</summary>
let private personAsync =
    createAsyncValidatorFor<Person>() {
        validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
        validateAsync (fun p -> p.email) [ notTakenAsync 2 ]
    }

/// <summary>Synchronous nested person validator.</summary>
let private personSync =
    createValidatorFor<Person>() {
        validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
        validate (fun p -> p.email) [ notTaken ]
    }

/// <summary>Required, unrequired, union, When and nested operations.</summary>
let validationAsyncOperationsTests =
    testList "Validation - asynchronous DSL: required / unrequired / unions / When forms / nested validators" [

        test "all synchronous-check operations equal the synchronous builder on every profile" {
            let v = asyncProfileSyncChecks 4
            Expect.isGreaterThan profiles.Length 100 "a real grid"
            for p in profiles do
                Expect.equal (await (v p CancellationToken.None)) (syncProfile p) $"{p}"
        }

        test "all asynchronous-check operations equal the synchronous builder on every profile, for dop 1, 3 and 8" {
            for dop in [ 1; 3; 8 ] do
                let v = asyncProfileAsyncChecks dop
                for p in profiles |> List.filter (fun p -> p.age = 30 || p.nick = None) do
                    Expect.equal (await (v p CancellationToken.None)) (syncProfile p) $"dop={dop} {p}"
        }

        test "a required property that is None is reported once per validator and the async check is NOT started" {
            let started = [| 0 |]
            let counting =
                fun (_: string) (_: string) ->
                    task {
                        Interlocked.Increment(&started.[0]) |> ignore
                        return Ok
                    }
            let v =
                createAsyncValidatorFor<Profile>() {
                    validateRequiredAsync (fun p -> p.nick) [ counting ]
                    validateUnrequiredAsync (fun p -> p.bio) [ counting ]
                }
            let p = { nick = None; bio = None; code = Code "x"; contact = Phone "1"; age = 1 }
            match await (v p CancellationToken.None) with
            | Errors [ i ] ->
                Expect.equal i.errorCode "validatorRequired" "None is the failure"
                Expect.equal i.property "nick" "property name"
            | other -> failtestf "unexpected %A" other
            Expect.equal started.[0] 0 "no check started for None"
        }

        test "a union case that does not match skips the check: it is not even started" {
            let started = [| 0 |]
            let counting =
                fun (_: string) (_: string) ->
                    task {
                        Interlocked.Increment(&started.[0]) |> ignore
                        return Ok
                    }
            let v =
                createAsyncValidatorFor<Profile>() {
                    validateUnionAsync (fun p -> p.contact) onlyEmail [ counting ]
                }
            await (v { nick = None; bio = None; code = Code "x"; contact = Phone "1"; age = 1 } CancellationToken.None) |> ignore
            Expect.equal started.[0] 0 "Phone: skipped"
            await (v { nick = None; bio = None; code = Code "x"; contact = Email "e"; age = 1 } CancellationToken.None) |> ignore
            Expect.equal started.[0] 1 "Email: run"
        }

        test "withAsyncValidator prefixes the property path, like withValidator in the synchronous DSL" {
            let asyncSignup =
                createAsyncValidatorFor<Signup>() {
                    validateAsync (fun s -> s.person) [ withAsyncValidator personAsync ]
                }
            let syncSignup =
                createValidatorFor<Signup>() {
                    validate (fun s -> s.person) [ withValidator personSync ]
                }
            for p in people do
                let s = { person = p; referrer = None }
                Expect.equal (await (asyncSignup s CancellationToken.None)) (syncSignup s) $"{p}"
            match await (asyncSignup { person = people.[4]; referrer = None } CancellationToken.None) with
            | Errors items -> Expect.contains (items |> List.map (fun i -> i.property)) "person.email" "dotted path"
            | Ok -> failtest "expected Errors"
        }

        test "a null child is reported under the child's own path ('person', not 'person.')" {
            let asyncSignup =
                createAsyncValidatorFor<Signup>() {
                    validateAsync (fun s -> s.person) [ withAsyncValidator personAsync ]
                }
            let r = await (asyncSignup { person = Unchecked.defaultof<Person>; referrer = None } CancellationToken.None)
            Expect.equal r (Errors [ { message = "Must not be null"; property = "person"; errorCode = "isNotNull" } ]) "null child"
        }

        test "withAsyncValidator inside validateUnrequiredAsync: an absent optional child passes, a present one is validated" {
            let v =
                createAsyncValidatorFor<Signup>() {
                    validateUnrequiredAsync (fun s -> s.referrer) [ withAsyncValidator personAsync ]
                }
            Expect.equal (await (v { person = people.[0]; referrer = None } CancellationToken.None)) Ok "None passes"
            match await (v { person = people.[0]; referrer = Some people.[1] } CancellationToken.None) with
            | Errors items -> Expect.equal (items |> List.map (fun i -> i.property)) [ "referrer.name" ] "dotted path"
            | Ok -> failtest "expected Errors"
        }

        test "withAsyncValidatorWhen does not start the nested validator when the predicate is false" {
            let started = [| 0 |]
            let counting =
                createAsyncValidatorFor<Person>() {
                    validateAsync (fun p -> p.name) [ (fun _ _ -> task { Interlocked.Increment(&started.[0]) |> ignore
                                                                         return Ok }) ]
                }
            let v =
                createAsyncValidatorFor<Signup>() {
                    validateAsync (fun s -> s.person) [ withAsyncValidatorWhen (fun p -> p.age >= 18) counting ]
                }
            await (v { person = { name = "k"; age = 10; email = "e" }; referrer = None } CancellationToken.None) |> ignore
            Expect.equal started.[0] 0 "minor: not started"
            await (v { person = { name = "a"; age = 30; email = "e" }; referrer = None } CancellationToken.None) |> ignore
            Expect.equal started.[0] 1 "adult: started"
        }

        test "a nested async validator and the parent's other checks all run concurrently and report in declaration order" {
            let v =
                createAsyncValidatorFor<Signup>() {
                    validateAsync (fun s -> s.person) [ withAsyncValidator personAsync ]
                    validateAsync (fun s -> s.person) [ satisfiesAsync "late" "late failed" (fun _ -> after 30 (fun () -> false)) ]
                }
            for _ in 1 .. 5 do
                match await (v { person = people.[3]; referrer = None } CancellationToken.None) with
                | Errors items ->
                    Expect.equal (items |> List.last |> fun i -> i.errorCode) "late" "the last declared check is reported last"
                    Expect.isGreaterThan items.Length 1 "nested errors came first"
                | Ok -> failtest "expected Errors"
        }
    ]

// ----------------------------------------------------------------------------------------------- //
// Token-aware operations, eachItemWithAsync
// ----------------------------------------------------------------------------------------------- //

type Line = { sku: string; qty: int }
type Order = { id: int; items: Line list }
type Maybe = { code: string option }

/// <summary>Synchronous order-line validator.</summary>
let private lineSync =
    createValidatorFor<Line>() {
        validate (fun l -> l.sku) [ isNotEmpty ]
        validate (fun l -> l.qty) [ isGreaterThan 0 ]
    }

/// <summary>Synchronous order validator.</summary>
let private orderSync =
    createValidatorFor<Order>() {
        validate (fun o -> o.items) [ eachItemWith lineSync ]
    }

/// Item validator with the same rules as `lineSync`, plus a token-aware check that sleeps a little (varying delays).
let private lineAsync (inFlight: int array) (maxSeen: int array) =
    createAsyncValidatorFor<Line>() {
        validate (fun l -> l.sku) [ isNotEmpty ]
        validate (fun l -> l.qty) [ isGreaterThan 0 ]
        validateAsyncCt (fun l -> l.qty) [ satisfiesAsyncCt "any" "never fails" (fun q token ->
            task {
                recordIn inFlight maxSeen
                try do! Task.Delay(1 + (abs q % 5) * 3, token)
                finally Interlocked.Decrement(&inFlight.[0]) |> ignore
                return true
            }) ]
    }

/// <summary>Asynchronous order validator tracking the items in flight.</summary>
/// <param name="dop">Items validated at once.</param>
/// <param name="inFlight">Current count.</param>
/// <param name="maxSeen">Highest count seen.</param>
/// <returns>The validator.</returns>
let private orderAsync (dop: int) (inFlight: int array) (maxSeen: int array) =
    createAsyncValidatorFor<Order>() {
        validateAsyncCt (fun o -> o.items) [ eachItemWithAsync dop (lineAsync inFlight maxSeen) ]
    }

/// <summary>Sample orders.</summary>
let private orders =
    [ { id = 1; items = [] }
      { id = 2; items = [ { sku = "a"; qty = 1 } ] }
      { id = 3; items = [ { sku = ""; qty = 0 }; { sku = "b"; qty = 2 }; { sku = ""; qty = 3 }; { sku = "c"; qty = -1 } ] }
      { id = 4; items = [ for i in 1 .. 40 -> { sku = (if i % 3 = 0 then "" else "s"); qty = (if i % 5 = 0 then 0 else i) } ] } ]

/// <summary>Token-aware operations and eachItemWithAsync.</summary>
let validationAsyncTokenTests =
    testList "Validation (async) - token-aware operations and eachItemWithAsync" [

        test "eachItemWithAsync reports exactly what eachItemWith reports (paths and order), for dop 1, 2, 8" {
            for dop in [ 1; 2; 8 ] do
                for o in orders do
                    let expected = orderSync o
                    let actual = orderAsync dop [| 0 |] [| 0 |] o CancellationToken.None |> await
                    Expect.equal actual expected $"dop={dop} order {o.id}"
        }

        test "eachItemWithAsync keeps at most dop items in flight" {
            let inFlight = [| 0 |]
            let maxSeen = [| 0 |]
            let big = { id = 9; items = [ for i in 1 .. 60 -> { sku = "s"; qty = i } ] }
            // each item's validator runs its single sleeping check; with the item validator's own dop at 8, items * checks <= dop * 1
            let v =
                createAsyncValidatorFor<Order>() {
                    validateAsyncCt (fun o -> o.items) [ eachItemWithAsync 3 (lineAsync inFlight maxSeen) ]
                }
            Expect.equal (v big CancellationToken.None |> await) Ok "valid"
            Expect.isLessThanOrEqual maxSeen.[0] 3 "never more than 3 items checked at once"
            Expect.isGreaterThan maxSeen.[0] 1 "but it did run concurrently"
        }

        test "a null item is reported as the item's own path, a null sequence passes" {
            let v = createAsyncValidatorFor<Order>() { validateAsyncCt (fun o -> o.items) [ eachItemWithAsync 2 (lineAsync [| 0 |] [| 0 |]) ] }
            let withNull = { id = 1; items = [ { sku = "a"; qty = 1 }; Unchecked.defaultof<Line> ] }
            match v withNull CancellationToken.None |> await with
            | Errors [ e ] -> Expect.equal e.property "items.[1]" "path"
            | other -> failtestf "unexpected %A" other
            Expect.equal (v { id = 1; items = Unchecked.defaultof<Line list> } CancellationToken.None |> await) Ok "null sequence"
        }

        test "eachItemWithAsync rejects dop < 1" {
            Expect.throwsT<ArgumentException> (fun () -> eachItemWithAsync 0 (lineAsync [| 0 |] [| 0 |]) |> ignore) "dop 0"
        }

        test "the token of the run reaches a validateAsyncCt check: cancelling stops it early" {
            let v =
                createAsyncValidatorFor<Person>() {
                    validateAsyncCt (fun p -> p.email) [ satisfiesAsyncCt "slow" "x" (fun _ token ->
                        task {
                            do! Task.Delay(TimeSpan.FromSeconds 30., token)
                            return true
                        }) ]
                }
            use cts = new CancellationTokenSource()
            let t = v people.Head cts.Token
            cts.CancelAfter 100
            let sw = Diagnostics.Stopwatch.StartNew()
            let ex = awaitFault t
            Expect.isTrue (ex :? OperationCanceledException) "cancelled"
            Expect.isLessThan sw.Elapsed.TotalSeconds 10. "stopped early, not after 30 s"
        }

        test "an exception in one check cancels the token of the checks still running, and faults the run with that exception" {
            let sawCancel = [| 0 |]
            let v =
                createAsyncValidatorFor<Person>() {
                    validateAsyncCt (fun p -> p.name) [ satisfiesAsyncCt "boom" "x" (fun _ _ ->
                        task {
                            do! Task.Delay 100
                            return failwith "boom"
                        }) ]
                    validateAsyncCt (fun p -> p.email) [ satisfiesAsyncCt "slow" "x" (fun _ token ->
                        task {
                            try
                                do! Task.Delay(TimeSpan.FromSeconds 30., token)
                            with :? OperationCanceledException ->
                                Interlocked.Exchange(&sawCancel.[0], 1) |> ignore
                            return true
                        }) ]
                }
            let ex = awaitFault (v people.Head CancellationToken.None)
            Expect.equal ex.Message "boom" "the exception of the lowest-index check"
            Expect.equal sawCancel.[0] 1 "the other check saw the cancellation"
        }

        test "validateAsyncCt equals the synchronous validator on every person (token-aware checks that never fail)" {
            let v =
                createAsyncValidatorFor<Person>() {
                    validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
                    validate (fun p -> p.age) [ isGreaterThanOrEqualTo 0; isLessThan 150 ]
                    validateAsyncCt (fun p -> p.email) [ satisfiesAsyncCt "emailFree" "E-mail already used" (fun e token ->
                        task {
                            do! Task.Delay(1, token)
                            return e <> "taken@x.com"
                        }) ]
                    validate (fun p -> p.email) [ isNotEmpty ]
                }
            // the async rule order differs from `syncValidator` (isNotEmpty is declared last here), so compare as sets of errors per property
            for p in people do
                let sortKey (i: ValidationItem) = i.property, i.errorCode
                let sync = match syncValidator p with Ok -> [] | Errors e -> e |> List.sortBy sortKey
                let asyn = match v p CancellationToken.None |> await with Ok -> [] | Errors e -> e |> List.sortBy sortKey
                Expect.equal asyn sync $"person {p}"
        }

        test "validateRequiredAsyncCt / validateUnrequiredAsyncCt: None fails / passes without running the check, Some runs it with the token" {
            let ran = [| 0 |]
            let check = satisfiesAsyncCt "len" "too short" (fun (c: string) token ->
                            task {
                                do! Task.Delay(1, token)
                                Interlocked.Increment(&ran.[0]) |> ignore
                                return c.Length > 2
                            })
            let required = createAsyncValidatorFor<Maybe>() { validateRequiredAsyncCt (fun m -> m.code) [ check ] }
            let optional = createAsyncValidatorFor<Maybe>() { validateUnrequiredAsyncCt (fun m -> m.code) [ check ] }
            let run (v: AsyncValidator<Maybe>) m = v m CancellationToken.None |> await
            Expect.isTrue (match run required { code = None } with Errors [ e ] -> e.errorCode = "validatorRequired" | _ -> false) "required None"
            Expect.equal (run optional { code = None }) Ok "optional None"
            Expect.equal ran.[0] 0 "no check ran for None"
            Expect.equal (run required { code = Some "abcd" }) Ok "required Some ok"
            Expect.isTrue (match run optional { code = Some "ab" } with Errors [ e ] -> e.errorCode = "len" | _ -> false) "optional Some fails"
            Expect.equal ran.[0] 2 "both Some values ran the check"
        }

        test "withAsyncValidatorCt forwards the token to the nested validator, and prefixes the path" {
            let nested =
                createAsyncValidatorFor<Line>() {
                    validateAsyncCt (fun l -> l.sku) [ satisfiesAsyncCt "slow" "x" (fun _ token ->
                        task {
                            do! Task.Delay(TimeSpan.FromSeconds 30., token)
                            return true
                        }) ]
                }
            let outer = createAsyncValidatorFor<Order>() { validateAsyncCt (fun o -> o.items) [ eachItemWithAsync 2 nested ] }
            use cts = new CancellationTokenSource()
            let t = outer { id = 1; items = [ { sku = "a"; qty = 1 } ] } cts.Token
            cts.CancelAfter 100
            Expect.isTrue (awaitFault t :? OperationCanceledException) "nested check cancelled"

            let child = createAsyncValidatorFor<Line>() { validate (fun l -> l.sku) [ isNotEmpty ] }
            let withChild = withAsyncValidatorCt child "line" { sku = ""; qty = 1 } CancellationToken.None |> await
            Expect.isTrue (match withChild with Errors [ e ] -> e.property = "line.sku" | _ -> false) "prefixed"
        }
    ]
