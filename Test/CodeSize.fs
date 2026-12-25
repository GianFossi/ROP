// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     25/12/2026
// Purpose:  Guards the size of the code generated for returns { } blocks: it must grow linearly with the let! count.
//
// REVISIONS:
//
// 25/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>Tests on the size of the code the compiler generates for <c>returns { }</c>.</summary>
module CodeSizeTests

open System.Reflection
open Expecto
open ROP

/// <summary>Step adding its input to the warnings, so that the order can be checked.</summary>
/// <remarks>Its case is not known while compiling: with a constant result the compiler drops the unused branch of
/// <c>bind</c>, and the growth this file guards against does not appear.</remarks>
/// <param name="x">Input.</param>
/// <returns>x + 1 with the warning x, or a Failure of a negative input.</returns>
let private step (x: int) : Returns<int,int> = if x < 0 then Returns.fail x else Returns.warn x (x + 1)

/// <summary>Block with 5 steps.</summary>
module Five =
    /// <summary>Five let! in one block.</summary>
    /// <param name="x0">Input.</param>
    /// <returns>The sum of the steps.</returns>
    let run (x0: int) = returns {
        let! x1 = step x0
        let! x2 = step x1
        let! x3 = step x2
        let! x4 = step x3
        let! x5 = step x4
        return x0 + x1 + x2 + x3 + x4 + x5
    }

/// <summary>Block with 10 steps.</summary>
module Ten =
    /// <summary>Ten let! in one block.</summary>
    /// <param name="x0">Input.</param>
    /// <returns>The sum of the steps.</returns>
    let run (x0: int) = returns {
        let! x1 = step x0
        let! x2 = step x1
        let! x3 = step x2
        let! x4 = step x3
        let! x5 = step x4
        let! x6 = step x5
        let! x7 = step x6
        let! x8 = step x7
        let! x9 = step x8
        let! x10 = step x9
        return x0 + x1 + x2 + x3 + x4 + x5 + x6 + x7 + x8 + x9 + x10
    }

/// <summary>Bytes of IL in a type and in its nested types (closures are nested types).</summary>
/// <param name="t">The type.</param>
/// <returns>The size in bytes.</returns>
let rec private ilSize (t: System.Type) : int =
    let flags = BindingFlags.Public ||| BindingFlags.NonPublic ||| BindingFlags.Static ||| BindingFlags.Instance ||| BindingFlags.DeclaredOnly
    let methods = t.GetMethods flags |> Seq.cast<MethodBase>
    let constructors = t.GetConstructors flags |> Seq.cast<MethodBase>
    let own =
        Seq.append methods constructors
        |> Seq.sumBy (fun m -> match m.GetMethodBody() with null -> 0 | body -> body.GetILAsByteArray().Length)
    own + (t.GetNestedTypes flags |> Seq.sumBy ilSize)

/// <summary>Size of the code of a module of this file.</summary>
/// <param name="name">Module name.</param>
/// <returns>The size in bytes.</returns>
let private moduleSize (name: string) : int =
    ilSize (Assembly.GetExecutingAssembly().GetType("CodeSizeTests+" + name, true))

/// <summary>Test suite: Returns - generated code size.</summary>
let codeSizeTests =
    testList "Returns - generated code size" [
        testCase "twice the let! gives about twice the code, not 2^5 times" <| fun () ->
            let five, ten = moduleSize "Five", moduleSize "Ten"
            Expect.isGreaterThan five 0 "the code of the block is found"
            Expect.isLessThan ten (4 * five) (sprintf "5 let!: %d bytes, 10 let!: %d bytes" five ten)

        testCase "a long block keeps values and warnings in order" <| fun () ->
            match Ten.run 1 with
            | Success (value, warnings) ->
                Expect.equal value (List.sum [ 1 .. 11 ]) "value"
                Expect.equal warnings [ 1 .. 10 ] "warnings, oldest first"
            | Failure errors -> failtestf "unexpected failure: %A" errors
    ]
