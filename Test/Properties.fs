// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  FsCheck property tests: Returns laws and traversal equivalences.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Standard file header and code comments.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// Property-based tests (FsCheck): the functor, applicative and monad laws of Returns, and the equivalences
/// between the traversal variants. Messages are strings; generated shapes cover Success with and without
/// warnings and Failure with one or more errors.
module PropertyTests

open Expecto
open FsCheck
open ROP

/// <summary>The Returns type exercised by the properties.</summary>
type R = Returns<int, string>

/// Generator of Returns values of every shape.
let private genReturns : Gen<R> =
    let msgs = Gen.listOfLength 3 (Gen.elements [ "a"; "b"; "c"; "d" ]) |> Gen.map (fun l -> l)
    let shortMsgs = Gen.sized (fun s -> Gen.choose (0, min s 3) >>= fun n -> Gen.listOfLength n (Gen.elements [ "a"; "b"; "c" ]))
    ignore msgs
    Gen.oneof [
        gen { let! v = Arb.generate<int>
              let! ws = shortMsgs
              return Success (v, ws) }
        gen { let! es = shortMsgs
              return Failure (if List.isEmpty es then [ "e" ] else es) }
    ]

/// <summary>FsCheck generators.</summary>
type Generators =
    /// <summary>Arbitrary Returns values.</summary>
    static member Returns () : Arbitrary<R> = Arb.fromGen genReturns

/// <summary>FsCheck configuration: custom generator, 300 cases.</summary>
let private config = { FsCheckConfig.defaultConfig with arbitrary = [ typeof<Generators> ]; maxTest = 300 }

/// <summary>Declares a property test with the shared configuration.</summary>
/// <param name="name">Test name.</param>
/// <param name="p">The property.</param>
/// <returns>The test.</returns>
let private prop name (p: 'a) = testPropertyWithConfig config name p

/// Switch functions derived from a seed, so that FsCheck can shrink and replay them.
let private switchFrom (tag: string) (k: int) : int -> R =
    fun x ->
        match abs k % 3 with
        | 0 -> Returns.ok (x + k)
        | 1 -> Returns.warn tag (x + k)
        | _ -> if x % 2 = 0 then Returns.fail (tag + "!") else Returns.ok (x - k)

/// <summary>Functor, monad and applicative laws.</summary>
let returnsLawTests =
    testList "Returns - properties (laws)" [
        prop "functor identity: map id = id" (fun (r: R) -> Returns.map id r = r)
        prop "functor composition: map (g << f) = map g << map f" (fun (r: R) (a: int) (b: int) ->
            let f x = x + a
            let g x = x * b
            Returns.map (g << f) r = (Returns.map f r |> Returns.map g))
        prop "monad left identity: bind f (ok x) = f x" (fun (x: int) (k: int) ->
            let f = switchFrom "f" k
            Returns.bind f (Returns.ok x) = f x)
        prop "monad right identity: bind ok r = r" (fun (r: R) -> Returns.bind Returns.ok r = r)
        prop "bind agrees with map when the switch always succeeds cleanly" (fun (r: R) (a: int) ->
            Returns.bind (fun x -> Returns.ok (x + a)) r = Returns.map (fun x -> x + a) r)
        prop "bind never changes the outcome kind of a failure" (fun (es: string list) (k: int) ->
            let es = if List.isEmpty es then [ "e" ] else es
            Returns.isSuccess (Returns.bind (switchFrom "f" k) (Failure es)) = false)
        prop "applicative identity: apply (ok id) r = r" (fun (r: R) -> Returns.apply (Returns.ok id) r = r)
        prop "applicative homomorphism: apply (ok f) (ok x) = ok (f x)" (fun (x: int) (a: int) ->
            (Returns.apply (Returns.ok (fun v -> v + a)) (Returns.ok x) : R) = Returns.ok (x + a))
        prop "failures accumulate in order under apply" (fun (e1: string) (e2: string) ->
            let r : Returns<int,string> = Returns.apply (Failure [ e1 ] : Returns<int -> int, string>) (Failure [ e2 ])
            r = Failure [ e1; e2 ])
    ]

/// <summary>Properties of the traversals.</summary>
let returnsTraversalPropertyTests =
    testList "Returns - properties (traversals)" [
        prop "traverseList succeeds iff every item succeeds" (fun (xs: int list) (k: int) ->
            let f = switchFrom "f" k
            let r = Returns.traverseList f xs
            Returns.isSuccess r = (xs |> List.forall (f >> Returns.isSuccess)))
        prop "traverseList keeps the values in input order when everything succeeds" (fun (xs: int list) (a: int) ->
            match Returns.traverseList (fun x -> Returns.ok (x + a)) xs with
            | Success (vs, []) -> vs = List.map (fun x -> x + a) xs
            | _ -> false)
        prop "traverseList collects every failure, in input order" (fun (xs: int list) ->
            let f x : R = if x % 2 = 0 then Returns.fail (string x) else Returns.ok x
            match Returns.traverseList f xs with
            | Failure es -> es = (xs |> List.filter (fun x -> x % 2 = 0) |> List.map string)
            | Success _ -> xs |> List.forall (fun x -> x % 2 <> 0))
        prop "traverseListFailFast reports exactly the first failure" (fun (xs: int list) ->
            let f x : R = if x % 2 = 0 then Returns.fail (string x) else Returns.ok x
            match Returns.traverseListFailFast f xs with
            | Failure es -> (match List.tryFind (fun x -> x % 2 = 0) xs with Some x -> es = [ string x ] | None -> false)
            | Success _ -> xs |> List.forall (fun x -> x % 2 <> 0))
        prop "traverseList and traverseListFailFast agree when nothing fails" (fun (xs: int list) (a: int) ->
            let f x : R = Returns.warn "w" (x + a)
            Returns.traverseList f xs |> Returns.isSuccess = (Returns.traverseListFailFast f xs |> Returns.isSuccess)
            && (Returns.traverseList f xs |> Returns.toResult |> Result.map fst) = (Returns.traverseListFailFast f xs |> Returns.toResult |> Result.map fst))
        prop "traverseList f = sequenceList (List.map f)" (fun (xs: int list) (k: int) ->
            let f = switchFrom "f" k
            Returns.traverseList f xs = Returns.sequenceList (List.map f xs))
        prop "traverseArray agrees with traverseList" (fun (xs: int list) (k: int) ->
            let f = switchFrom "f" k
            (Returns.traverseArray f (List.toArray xs) |> Returns.map List.ofArray) = Returns.traverseList f xs)
    ]

/// <summary>Parallel traversals equal the sequential ones.</summary>
let returnsParallelPropertyTests =
    testList "Returns - properties (parallel equals sequential)" [
        prop "ReturnsParallel.traverseList = traverseList" (fun (xs: int list) (k: int) ->
            let f = switchFrom "f" k
            ReturnsParallel.traverseList (System.Threading.Tasks.ParallelOptions()) f xs = Returns.traverseList f xs)
        prop "ReturnsParallel.traverseListFailFast = traverseListFailFast" (fun (xs: int list) (k: int) ->
            let f = switchFrom "f" k
            ReturnsParallel.traverseListFailFast (System.Threading.Tasks.ParallelOptions()) f xs = Returns.traverseListFailFast f xs)
    ]
