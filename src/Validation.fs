// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Based on: work by James Randall ( https://github.com/JamesRandall/AccidentalFish.FSharp.Validation ).
// Date:     21/11/2021
// Purpose:  Synchronous and asynchronous DSL for record and property validation.
//
// REVISIONS:
//
// 21/11/2021: Start.
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 27/05/2026: Performance improvements on list operations.
// 08/07/2026: Overall check, missing features implemented and bugs fixed.
// 23/09/2026: Hot-path optimizations.
// 08/12/2026: Bridge to Returns and null-record guard.
// 08/12/2026: Asynchronous DSL, cancellation token, eachItemWithAsync (1.3.0).
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: XML documentation warnings (3390) resolved.
// 08/12/2026: Completed the XML documentation (summary, parameters and return value).
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// Contains error propagation functions and a computation expression builder for Railway-Oriented-Programming (ROP).
/// </summary>
namespace ROP

// ****************************************************************************************************** //
// ****************************************************************************************************** //

open System
open System.Linq.Expressions
open System.Threading
open System.Threading.Tasks

// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// A record/property validation DSL built on top of a <c>ValidatorBuilder&lt;'targetType&gt;</c> computation
/// expression. Validators are declared per-property (using quoted property-getter expressions so the
/// property name can be recovered at validator-construction time), and every validator is run against the
/// record when the resulting validation function is invoked, collecting ALL failing properties rather than
/// short-circuiting on the first one.
/// </summary>
module Validation =

    /// <summary>
    /// A single validation failure: the human-readable message, the (possibly dotted/indexed) property path
    /// it applies to, and a machine-readable error code identifying which validator raised it.
    /// </summary>
    type ValidationItem =
        {
            /// <summary>
            /// Human-readable description of why the validation failed.
            /// </summary>
            message: string
            /// <summary>
            /// The property path (e.g. "Name", "Address.City", "Items.[2].Sku") the failure relates to.
            /// </summary>
            property: string
            /// <summary>
            /// A machine-readable code identifying the validator that produced this failure (e.g. "isNotEmpty").
            /// </summary>
            errorCode: string
        }

    /// <summary>
    /// The outcome of running a validator (or a full validation pipeline): either <c>Ok</c> (nothing failed)
    /// or <c>Errors</c> carrying every <c>ValidationItem</c> that failed.
    /// </summary>
    type ValidationState =
        /// <summary>
        /// One or more validation failures occurred.
        /// </summary>
        | Errors of ValidationItem list
        /// <summary>
        /// Validation succeeded; there is nothing to report.
        /// </summary>
        | Ok

    /// <summary>
    /// Internal, type-erased representation of a single "validate this property" declaration inside a
    /// <c>ValidatorBuilder</c> computation expression.
    /// </summary>
    type PropertyValidatorConfig =
        {
            /// <summary>
            /// Determines whether this property's validators should run at all for a given record instance
            /// (used to implement the conditional "...When" operations); always-true for the unconditional ones.
            /// </summary>
            predicate: (obj -> bool)
            /// <summary>
            /// The compiled validator functions to run against the record (each closes over the property getter),
            /// each producing its own independent <c>ValidationState</c>.
            /// </summary>
            validators: (obj -> ValidationState) list
        }

    /// <summary>
    /// The result of unwrapping a union-typed property before validating its payload:
    /// either the unwrapped inner value should be validated, or validation of this property should be skipped entirely.
    /// </summary>
    type MatchResult<'propertyType> =
        /// <summary>
        /// The wrapped value was matched and should be validated as 'propertyType.
        /// </summary>
        | Unwrapped of 'propertyType
        /// <summary>
        /// The wrapped value did not match the expected case; skip validation for this property.
        /// </summary>
        | Ignore

    /// <summary>
    /// Extracts the property name (or path) referenced by a quoted property-getter expression, e.g.
    /// <c>fun (x:Person) -> x.Name</c> yields <c>"Name"</c>.
    /// </summary>
    /// <param name="expression">The quoted lambda expression that reads the target property off the record.</param>
    /// <returns>The property name/path with the leading parameter-qualifier stripped off, if any.</returns>
    let private getPropertyPath (expression:Expression<Func<'commandType, 'propertyType>>) =
        // The compiled expression tree's default ToString() renders something like "x.Name" (parameter name
        // followed by the member-access chain) - splitting on the first dot strips the parameter identifier,
        // leaving just the property path.
        let objectQualifiedExpression = expression.Body.ToString()
        let indexOfDot = objectQualifiedExpression.IndexOf('.')
        if indexOfDot = -1 then
            // No dot found (unexpected shape) - fall back to the raw rendered expression.
            objectQualifiedExpression
        else
            objectQualifiedExpression.Substring(indexOfDot+1)

    /// <summary>
    /// Wraps a plain property validator (string -> 'propertyType -> ValidationState) into a type-erased
    /// <c>obj -> ValidationState</c> function bound to a specific property, ready to be stored in a
    /// <c>PropertyValidatorConfig</c>.
    /// </summary>
    /// <param name="propertyGetterExpr">The quoted property-getter expression identifying which property to read and name.</param>
    /// <param name="validator">The validator function to invoke with the property name and the property's value.</param>
    let private packageValidator (propertyGetterExpr:Expression<Func<'targetType, 'propertyType>>) (validator:(string -> 'propertyType -> ValidationState)) =
        // Recover the property's display name from the quoted expression once, at validator-construction time.
        let propertyName = propertyGetterExpr |> getPropertyPath

        // Compile the expression tree into an actual delegate once (not per validated record) for fast repeated invocation.
        let propertyGetter = propertyGetterExpr.Compile()
        // The record is passed through as `obj` because PropertyValidatorConfig is type-erased; downcast it back
        // to 'targetType before reading the property off it.
        fun (value:obj) -> validator propertyName (propertyGetter.Invoke(value :?> 'targetType))

    /// <summary>
    /// Like <see cref="packageValidator"/>, but first unwraps a single-case union (e.g. a domain primitive such
    /// as <c>EmailAddress</c>) into its underlying primitive value before running the validator on it.
    /// </summary>
    /// <param name="propertyGetterExpr">The quoted property-getter expression identifying the wrapped property.</param>
    /// <param name="unwrapper">Extracts the underlying primitive value out of the single-case union.</param>
    /// <param name="validator">The validator function to invoke with the property name and the unwrapped value.</param>
    let private packageValidatorWithSingleCaseUnwrapper (propertyGetterExpr:Expression<Func<'targetType, 'wrappedPropertyType>>)
                                                        (unwrapper:'wrappedPropertyType -> 'propertyType)
                                                        (validator:(string -> 'propertyType -> ValidationState)) =
        let propertyName = propertyGetterExpr |> getPropertyPath

        let propertyGetter = propertyGetterExpr.Compile()
        // Read the wrapped value off the record, then unwrap it before handing it to the validator.
        fun (value:obj) -> validator propertyName (unwrapper (propertyGetter.Invoke(value :?> 'targetType)))

    /// <summary>
    /// Like <see cref="packageValidatorWithSingleCaseUnwrapper"/>, but for multi-case unions where the unwrap
    /// operation may legitimately fail to match (in which case validation of this property is skipped).
    /// </summary>
    /// <param name="propertyGetterExpr">The quoted property-getter expression identifying the wrapped property.</param>
    /// <param name="unwrapper">Attempts to unwrap the union case; returns <c>Ignore</c> if it doesn't apply.</param>
    /// <param name="validator">The validator function to invoke with the property name and the unwrapped value.</param>
    let private packageValidatorWithUnwrapper (propertyGetterExpr:Expression<Func<'targetType, 'wrappedPropertyType>>)
                                                        (unwrapper:'wrappedPropertyType -> MatchResult<'propertyType>)
                                                        (validator:(string -> 'propertyType -> ValidationState)) =
        let propertyName = propertyGetterExpr |> getPropertyPath

        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) ->
            // Read the wrapped value and attempt to unwrap it; only run the validator if the case matched.
            match (unwrapper (propertyGetter.Invoke(value :?> 'targetType))) with
            | Unwrapped unwrappedValue -> validator propertyName unwrappedValue
            | Ignore -> Ok

    /// <summary>
    /// Wraps a property validator for a required (<c>option</c>-typed) property: <c>None</c> is itself reported
    /// as a validation failure, and the validator only runs against the unwrapped value when it is <c>Some</c>.
    /// </summary>
    /// <param name="propertyGetterExpr">The quoted property-getter expression identifying the optional property.</param>
    /// <param name="validator">The validator function to invoke with the property name and the unwrapped value when present.</param>
    let private packageValidatorRequired (propertyGetterExpr:Expression<Func<'targetType, 'propertyType option>>) (validator:(string -> 'propertyType -> ValidationState)) =
        let propertyName = propertyGetterExpr |> getPropertyPath

        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) -> match propertyGetter.Invoke(value :?> 'targetType) with
                           | Some v -> validator propertyName v
                           // Missing (None) is itself the failure for a "required" property - the inner validator never runs.
                           | None -> Errors([{ errorCode="validatorRequired" ; property=propertyName ; message = "Option type is required" }])

    /// <summary>
    /// Wraps a property validator for an optional (<c>option</c>-typed) property: <c>None</c> is treated as a
    /// pass (nothing to validate), and the validator only runs against the unwrapped value when it is <c>Some</c>.
    /// </summary>
    /// <param name="propertyGetterExpr">The quoted property-getter expression identifying the optional property.</param>
    /// <param name="validator">The validator function to invoke with the property name and the unwrapped value when present.</param>
    let private packageValidatorUnrequired (propertyGetterExpr:Expression<Func<'targetType, 'propertyType option>>) (validator:(string -> 'propertyType -> ValidationState)) =
        let propertyName = propertyGetterExpr |> getPropertyPath

        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) -> match propertyGetter.Invoke(value :?> 'targetType) with
                           | Some v -> validator propertyName v
                           // Absent (None) is fine for an "unrequired" property - simply skip validation.
                           | None -> Ok

    /// <summary>
    /// Wraps a strongly-typed record predicate (used by the "...When" operations to decide whether a property's
    /// validators should run at all) into the type-erased <c>obj -> bool</c> shape stored in <c>PropertyValidatorConfig</c>.
    /// </summary>
    /// <param name="predicate">The strongly-typed predicate over the whole record.</param>
    /// <param name="value">The record, boxed.</param>
    let private packagePredicate (predicate:('targetType -> bool)) =
        fun (value:obj) -> predicate (value :?> 'targetType)

    /// <summary>
    /// Computation-expression builder that accumulates per-property validator declarations (via the
    /// <c>validate</c>/<c>validateWhen</c>/... custom operations) and, on <c>Run</c>, produces a single
    /// <c>'targetType -> ValidationState</c> function that runs every declared validator against a record
    /// and aggregates ALL resulting failures (it does not short-circuit on the first failing property).
    /// </summary>
    type ValidatorBuilder<'targetType>() =

        /// <summary>Starts the computation expression with an empty list of property-validator declarations.</summary>
        member __.Yield (_: unit) : PropertyValidatorConfig list   =
            []

        /// <summary>
        /// Finishes the computation expression, compiling the accumulated <c>PropertyValidatorConfig</c> list
        /// into the actual validation function that will be invoked against records.
        /// </summary>
        /// <param name="config">The list of property-validator declarations accumulated by the CE.</param>
        /// <returns>A function that validates a <c>'targetType</c> record, aggregating every failure found.</returns>
        member __.Run (config: PropertyValidatorConfig list) =
            let execValidation (record:'targetType) : ValidationState =
                // Box once (a no-op for reference types) rather than once per predicate and per validator.
                let boxed = record :> obj
                // A null record is reported as a validation error instead of letting the property getters throw
                // NullReferenceException. The path is empty here; a parent validator prefixes it (see runChildValidator).
                if isNull boxed then Errors [ { message = "Must not be null"; property = ""; errorCode = "isNotNull" } ] else
                // Single pass without intermediate lists: property blocks whose predicate says they don't apply
                // (e.g. validateWhen) are skipped; the item lists of failing validators are collected in reverse
                // and concatenated once at the end, so a valid record allocates nothing here.
                let mutable failuresRev : ValidationItem list list = []
                for p in config do
                    if p.predicate boxed then
                        for validator in p.validators do
                            match validator boxed with
                            | Errors e -> failuresRev <- e :: failuresRev
                            | Ok -> ()
                match failuresRev with
                | [] -> Ok
                | _ ->
                    match List.concat (List.rev failuresRev) with
                    | []      -> Ok
                    | results -> Errors results
            execValidation

        /// <summary>
        /// Declares one or more validators for a property, unconditionally run for every record instance.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property to validate.</param>
        /// <param name="validatorFunctions">The validators to run against the selected property's value.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validate")>]
        member this.validate (config: PropertyValidatorConfig list,
                              propertyGetter:Expression<Func<'targetType,'propertyType>>,
                              validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    // Always applies - no conditional gating.
                    predicate  = (fun _ -> true) |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidator propertyGetter)
                }
            ]

        /// <summary>
        /// Declares one or more validators for a property wrapped in a single-case union, unwrapping it to its
        /// underlying primitive value before validating.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Extracts the underlying primitive value out of the single-case union.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateSingleCaseUnion")>]
        member this.validateSingleCaseUnion(config: PropertyValidatorConfig list,
                                            propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                            (unwrapper:'wrappedPropertyType -> 'propertyType),
                                            validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = (fun _ -> true) |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorWithSingleCaseUnwrapper propertyGetter unwrapper)
                }
            ]

        /// <summary>
        /// Declares one or more validators for a property wrapped in a multi-case union, unwrapping it (when the
        /// case matches) before validating; when the union case doesn't match, validation is skipped for this property.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Attempts to unwrap the relevant case; returns <c>Ignore</c> when it doesn't apply.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnion")>]
        member this.validateUnion(config: PropertyValidatorConfig list,
                                  propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                  (unwrapper:'wrappedPropertyType -> MatchResult<'propertyType>),
                                  validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = (fun _ -> true) |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorWithUnwrapper propertyGetter unwrapper)
                }
            ]

        /// <summary>
        /// Declares one or more validators for a required (<c>option</c>-typed) property: missing (<c>None</c>)
        /// is itself reported as a failure, and the validators run against the value only when present.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value when present.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequired")>]
        member this.validateRequired (config: PropertyValidatorConfig list,
                                      propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                      validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = (fun _ -> true) |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorRequired propertyGetter)
                }
            ]

        /// <summary>
        /// Declares one or more validators for an optional (<c>option</c>-typed) property: missing (<c>None</c>)
        /// is treated as a pass, and the validators run against the value only when present.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value when present.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequired")>]
        member this.validateUnrequired (config: PropertyValidatorConfig list,
                                        propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                        validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = (fun _ -> true) |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorUnrequired propertyGetter)
                }
            ]

        /// <summary>
        /// Declares one or more validators for a property that only run when the given record-level predicate holds.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="predicate">Record-level condition gating whether this property's validators run at all.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property to validate.</param>
        /// <param name="validatorFunctions">The validators to run against the selected property's value.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateWhen")>]
        member this.validateWhen (config: PropertyValidatorConfig list,
                                  predicate:('targetType -> bool),
                                  propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                  validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    // Only applies when the caller-supplied record-level predicate holds.
                    predicate  = predicate |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidator propertyGetter)
                }
            ]

        /// <summary>
        /// Conditional variant of <see cref="validateRequired"/>: the required-option validators only run
        /// (and <c>None</c> is only treated as a failure) when the given record-level predicate holds.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="predicate">Record-level condition gating whether this property's validators run at all.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value when present.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequiredWhen")>]
        member this.validateRequiredWhen (config: PropertyValidatorConfig list,
                                          predicate:('targetType -> bool),
                                          propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                          validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = predicate |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorRequired propertyGetter)
                }
            ]

        /// <summary>
        /// Conditional variant of <see cref="validateUnrequired"/>: the optional-option validators only run
        /// when the given record-level predicate holds.
        /// </summary>
        /// <param name="config">The validator declarations accumulated so far.</param>
        /// <param name="predicate">Record-level condition gating whether this property's validators run at all.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The validators to run against the unwrapped value when present.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequiredWhen")>]
        member this.validateUnrequiredWhen (config: PropertyValidatorConfig list,
                                            predicate:('targetType -> bool),
                                            propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                            validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = predicate |> packagePredicate
                    validators = validatorFunctions |> List.map (packageValidatorUnrequired propertyGetter)
                }
            ]


    // General validators
    //
    // The comparison validators (isEqualTo ... isLessThan) are inline so that `=`, `<`, `>=`... are specialized to
    // the property type at the call site; non-inline, they went through generic comparison/equality, boxing both
    // operands on every check.

    /// <summary>
    /// Creates a validator that succeeds only if the property value equals <paramref name="comparisonValue"/>.
    /// </summary>
    /// <param name="comparisonValue">The value the property must equal.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isEqualTo comparisonValue =
        let comparator propertyName value =
            // Structural equality check against the closed-over comparison value.
            match value = comparisonValue with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must be equal to %O" comparisonValue; property = propertyName ; errorCode = "isEqualTo" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the property value does NOT equal <paramref name="comparisonValue"/>.
    /// </summary>
    /// <param name="comparisonValue">The value the property must not equal.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isNotEqualTo comparisonValue =
        let comparator propertyName value =
            match not (value = comparisonValue) with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must not be equal to %O" comparisonValue; property = propertyName ; errorCode = "isNotEqualTo" }])
        comparator

    /// <summary>
    /// Validator that succeeds only if the property value is not <c>null</c>.
    /// </summary>
    /// <param name="propertyName">The name/path of the property being validated (supplied by the CE plumbing).</param>
    /// <param name="value">The property value to check.</param>
    /// <returns><c>Ok</c> when the rule holds, otherwise <c>Errors</c> with the property name and an error code.</returns>
    let isNotNull propertyName value =
        match isNull(value) with
        | true -> Errors([{ message = "Must not be null"; property = propertyName ; errorCode = "isNotNull" }])
        | false -> Ok

    // Numeric validators

    /// <summary>
    /// Creates a validator that succeeds only if the property value is greater than or equal to <paramref name="minValue"/>.
    /// </summary>
    /// <param name="minValue">The inclusive minimum allowed value.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isGreaterThanOrEqualTo minValue =
        let comparator propertyName value =
            match value >= minValue with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must have a minimum value of %O" minValue; property = propertyName ; errorCode = "isGreaterThanOrEqualTo" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the property value is strictly greater than <paramref name="minValue"/>.
    /// </summary>
    /// <param name="minValue">The exclusive minimum allowed value.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isGreaterThan minValue =
        let comparator propertyName value =
            match value > minValue with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must be greater than %O" minValue; property = propertyName ; errorCode = "isGreaterThan" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the property value is less than or equal to <paramref name="maxValue"/>.
    /// </summary>
    /// <param name="maxValue">The inclusive maximum allowed value.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isLessThanOrEqualTo maxValue =
        let comparator propertyName value =
            match value <= maxValue with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must have a maximum value of %O" maxValue; property = propertyName ; errorCode = "isLessThanOrEqualTo" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the property value is strictly less than <paramref name="lessThanValue"/>.
    /// </summary>
    /// <param name="lessThanValue">The exclusive maximum allowed value.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let inline isLessThan lessThanValue =
        let comparator propertyName value =
            match value < lessThanValue with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must be less than %O" lessThanValue; property = propertyName ; errorCode = "isLessThan" }])
        comparator

    // Collection validators

    /// <summary>
    /// Validator that succeeds only if the sequence (this also applies to strings) is neither <c>null</c> nor empty.
    /// </summary>
    /// <param name="propertyName">The name/path of the property being validated (supplied by the CE plumbing).</param>
    /// <param name="value">The sequence to check.</param>
    // Length/emptiness of a sequence, reading string.Length directly: Seq.length/Seq.isEmpty have fast paths
    // for arrays, lists and ICollection, but walk a string char by char through a heap-allocated enumerator.
    /// <summary>Counts the items of a sequence using O(1) counts where available.</summary>
    /// <param name="value">The sequence.</param>
    /// <returns>The number of items.</returns>
    let private seqLength (value: seq<'item>) =
        match box value with
        | :? string as s -> s.Length
        | _ -> Seq.length value

    /// <summary>Whether a sequence is empty, using O(1) checks where available.</summary>
    /// <param name="value">The sequence.</param>
    /// <returns>True when empty.</returns>
    let private seqIsEmpty (value: seq<'item>) =
        match box value with
        | :? string as s -> s.Length = 0
        | _ -> Seq.isEmpty value

    /// <summary>Validates that a sequence or string is neither null nor empty.</summary>
    /// <param name="propertyName">Property reported in the error.</param>
    /// <param name="value">The value to check.</param>
    /// <returns>Ok, or Errors with code isNotEmpty.</returns>
    let isNotEmpty propertyName (value:seq<'item>) = // this also applies to strings
        // Seq.isEmpty short-circuits on the first element instead of fully enumerating (Seq.length),
        // which is both faster for large sequences and correct for infinite/lazy ones.
        if isNull(value) then
            Errors([{ message = "Must not be null"; property = propertyName ; errorCode = "isNotEmpty" }])
        elif seqIsEmpty value then
            Errors([{ message = "Must not be empty"; property = propertyName ; errorCode = "isNotEmpty" }])
        else
            Ok

    /// <summary>
    /// Validator that succeeds only if the sequence (this also applies to strings) is <c>null</c> or empty.
    /// </summary>
    /// <param name="propertyName">The name/path of the property being validated (supplied by the CE plumbing).</param>
    /// <param name="value">The sequence to check.</param>
    /// <returns><c>Ok</c> when the rule holds, otherwise <c>Errors</c> with the property name and an error code.</returns>
    let isEmpty propertyName (value:seq<'item>) = // this also applies to strings
        if not ( isNull(value) || seqIsEmpty value) then
            Errors([{ message = "Must be empty"; property = propertyName ; errorCode = "isEmpty" }])
        else
            Ok

    /// <summary>
    /// Creates a validator that runs <paramref name="validatorFunc"/> against every element of a sequence
    /// property, aggregating all per-item failures with their property path prefixed by the item's index
    /// (e.g. <c>"Items.[2].Sku"</c>).
    /// </summary>
    /// <param name="validatorFunc">The validator to apply to each item in the sequence.</param>
    /// <returns>A <c>string -&gt; seq&lt;'a&gt; -&gt; ValidationState</c> validator function (property name, then sequence).</returns>
    let eachItemWith (validatorFunc:('validatorTargetType->ValidationState)) =
        // Rewrites a single item-level ValidationItem's property to be prefixed with the root property name
        // and the item's index, e.g. "Sku" at index 2 under "Items" becomes "Items.[2].Sku".
        let buildIndexedPropertyName rootPropertyName index error =
            { error with property = sprintf "%s.[%d].%s" rootPropertyName index error.property }

        let comparator propertyName (items:seq<'validatorTargetType>) =
            // Single pass with a mutable accumulator, instead of building and concatenating a list-of-lists per item.
            let failures = ResizeArray()
            items
            |> Seq.iteri (fun index item ->
                // Validate each item independently; on failure, re-index its errors and collect them.
                match validatorFunc item with
                | Ok -> ()
                | Errors errors ->
                    for error in errors do
                        failures.Add(buildIndexedPropertyName propertyName index error))
            if failures.Count = 0 then Ok
            else Errors(List.ofSeq failures)
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the sequence has exactly <paramref name="length"/> elements.
    /// </summary>
    /// <param name="length">The required element count.</param>
    /// <returns>A <c>string -&gt; seq&lt;'a&gt; -&gt; ValidationState</c> validator function (property name, then sequence).</returns>
    let hasLengthOf length =
        let comparator propertyName (value:seq<'item>) =
            // Exact-count checks genuinely need the full length, so the sequence must be fully enumerated here.
            match (seqLength value) = length with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must have a length of %O" length; property = propertyName ; errorCode = "hasLengthOf" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the sequence has at least <paramref name="length"/> elements.
    /// </summary>
    /// <param name="length">The minimum required element count.</param>
    /// <returns>A <c>string -&gt; seq&lt;'a&gt; -&gt; ValidationState</c> validator function (property name, then sequence).</returns>
    let hasMinLengthOf length =
        let comparator propertyName (value:seq<'item>) =
            match (seqLength value) >= length with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must have a length no less than %O" length; property = propertyName ; errorCode = "hasMinLengthOf" }])
        comparator

    /// <summary>
    /// Creates a validator that succeeds only if the sequence has at most <paramref name="length"/> elements.
    /// </summary>
    /// <param name="length">The maximum allowed element count.</param>
    /// <returns>A <c>string -&gt; seq&lt;'a&gt; -&gt; ValidationState</c> validator function (property name, then sequence).</returns>
    let hasMaxLengthOf length =
        let comparator propertyName (value:seq<'item>) =
            match (seqLength value) <= length with
            | true -> Ok
            | false -> Errors([{ message = sprintf "Must have a length no greater than %O" length; property = propertyName ; errorCode = "hasMaxLengthOf" }])
        comparator

    // String validators

    /// <summary>
    /// Validator that succeeds only if the string is neither <c>null</c>, empty, nor made up entirely of whitespace.
    /// </summary>
    /// <param name="propertyName">The name/path of the property being validated (supplied by the CE plumbing).</param>
    /// <param name="value">The string to check.</param>
    /// <returns><c>Ok</c> when the rule holds, otherwise <c>Errors</c> with the property name and an error code.</returns>
    let isNotEmptyOrWhitespace propertyName (value:string) =
        // Checked from most to least specific so the error message pinpoints exactly which condition failed.
        if isNull(value) then
            Errors([{ message = "Must not be null"; property = propertyName ; errorCode = "isNotEmptyOrWhitespace" }])
        elif String.IsNullOrEmpty(value) then
            Errors([{ message = "Must not be empty"; property = propertyName ; errorCode = "isNotEmptyOrWhitespace" }])
        elif String.IsNullOrWhiteSpace(value) then
            Errors([{ message = "Must not be whitespace"; property = propertyName ; errorCode = "isNotEmptyOrWhitespace" }])
        else
            Ok

    // Function

    /// <summary>
    /// Adapts an arbitrary custom validator function (that ignores the property name) into the standard
    /// <c>string -&gt; 'a -&gt; ValidationState</c> validator shape expected by the CE.
    /// </summary>
    /// <param name="validatorFunc">The custom validation logic to run against the property's value.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property name, then value).</returns>
    let withFunction (validatorFunc:('validatorTargetType->ValidationState)) =
        let comparator _ (value:'validatorTargetType) =
            // The property name is intentionally discarded (`_`); this validator only cares about the value.
            validatorFunc value
        comparator


    // Sub-validators - very similar to functions but prefix the property name with the current property path

    /// <summary>
    /// Runs a nested validator (typically one produced by <see cref="createValidatorFor"/> for a child record
    /// type) against a value, and if it fails, prefixes every resulting error's property path with the current
    /// property path so nested failures read as e.g. <c>"Address.City"</c> rather than just <c>"City"</c>.
    /// </summary>
    /// <param name="value">The (child) value to validate.</param>
    /// <param name="propertyPath">The property path of the parent property under which the child is nested.</param>
    /// <param name="validatorFunc">The child validator to run.</param>
    let private runChildValidator value propertyPath (validatorFunc:('validatorTargetType->ValidationState)) =
        // Rewrites a single child-level ValidationItem's property to be prefixed with the parent property path.
        // An empty child path means the error is about the child itself (e.g. a null child record): the path is then just the parent's.
        let buildPrefixedPropertyName error =
            if String.IsNullOrEmpty error.property then { error with property = propertyPath }
            else { error with property = sprintf "%s.%s" propertyPath error.property }
        match (validatorFunc value) with
        | Ok -> Ok
        | Errors e -> Errors(e |> Seq.map buildPrefixedPropertyName |> Seq.toList)

    /// <summary>
    /// Creates a sub-validator that only runs a nested validator when <paramref name="predicate"/> holds for
    /// the value; otherwise it is treated as a pass. Resulting errors have their property path prefixed with
    /// the current property path.
    /// </summary>
    /// <param name="predicate">Condition gating whether the nested validator runs at all.</param>
    /// <param name="validatorFunc">The nested validator to run when the predicate holds.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property path, then value).</returns>
    let withValidatorWhen (predicate:'validatorTargetType->bool) (validatorFunc:('validatorTargetType->ValidationState)) =
        let comparator propertyPath (value:'validatorTargetType) =
            match predicate(value) with
            | true -> runChildValidator value propertyPath validatorFunc
            | false -> Ok
        comparator

    /// <summary>
    /// Creates a sub-validator that unconditionally runs a nested validator (typically for a child record
    /// property), prefixing any resulting errors' property paths with the current property path.
    /// </summary>
    /// <param name="validatorFunc">The nested validator to run.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; ValidationState</c> validator function (property path, then value).</returns>
    let withValidator (validatorFunc:('validatorTargetType->ValidationState)) =
        let comparator propertyPath (value:'validatorTargetType) =
            runChildValidator value propertyPath validatorFunc
        comparator

    /// <summary>
    /// Entry point of the validation DSL: creates a new <c>ValidatorBuilder&lt;'targetType&gt;</c> computation
    /// expression used to declare per-property validators for <c>'targetType</c>, e.g.
    /// <c>createValidatorFor&lt;Person&gt;() { validate (fun p -> p.Name) [isNotEmptyOrWhitespace] }</c>.
    /// </summary>
    /// <typeparam name="targetType">The record/class type the resulting validator will validate.</typeparam>
    /// <returns>A fresh <c>ValidatorBuilder&lt;'targetType&gt;</c> ready to accept <c>validate</c>/... declarations.</returns>
    let createValidatorFor<'targetType>() =
        ValidatorBuilder<'targetType>()

    // ----------------------------------------------------------------------------------------------- //
    // Bridge to Returns
    // ----------------------------------------------------------------------------------------------- //

    /// <summary>
    /// Converts the outcome of a validator into a <c>Returns</c>, so validation composes with the rest of the library
    /// (<c>returns { }</c>, <c>&gt;&gt;=</c>, <c>&amp;&amp;&amp;</c>, <c>traverseList</c>, <c>ReturnsTask</c>, ...).
    /// </summary>
    /// <remarks>
    /// <c>Ok</c> becomes a warning-free Success of unit; <c>Errors items</c> becomes a Failure carrying the SAME items in the
    /// SAME order. A hand-built <c>Errors []</c> is treated as <c>Ok</c> (the builder's own validators never produce it), so the
    /// result can never be a "failure without errors".
    /// </remarks>
    /// <param name="state">The result of running a validator.</param>
    /// <returns>A Success of unit, or a Failure with every <c>ValidationItem</c>.</returns>
    let toReturns (state: ValidationState) : Returns<unit, ValidationItem> =
        match state with
        | Ok -> Returns.ok ()
        | Errors [] -> Returns.ok ()
        | Errors items -> Failure items

    /// <summary>
    /// Like <see cref="toReturns"/>, but a passing validation yields the given value, which is the usual way to validate a
    /// record and keep going with it: <c>record |&gt; validator |&gt; Validation.toReturnsWith record</c>.
    /// </summary>
    /// <param name="value">The value to return when validation passed (typically the validated record).</param>
    /// <param name="state">The result of running a validator.</param>
    /// <returns>A Success of <paramref name="value"/>, or a Failure with every <c>ValidationItem</c>.</returns>
    let toReturnsWith (value: 'value) (state: ValidationState) : Returns<'value, ValidationItem> =
        match state with
        | Errors (_ :: _ as items) -> Failure items
        | _ -> Returns.ok value

    // ----------------------------------------------------------------------------------------------- //
    // Asynchronous validation
    // ----------------------------------------------------------------------------------------------- //

    /// <summary>
    /// An asynchronous validator: the record, a cancellation token, and a task of the validation outcome.
    /// Produced by <see cref="createAsyncValidatorFor"/>.
    /// </summary>
    type AsyncValidator<'targetType> = 'targetType -> CancellationToken -> Task<ValidationState>

    /// <summary>
    /// Internal, type-erased representation of one "validate this property" declaration of an
    /// <c>AsyncValidatorBuilder</c> (the asynchronous counterpart of <c>PropertyValidatorConfig</c>).
    /// </summary>
    type AsyncPropertyValidatorConfig =
        {
            /// <summary>
            /// Whether this declaration applies to a given record (always true for the unconditional operations).
            /// </summary>
            predicate: (obj -> bool)
            /// <summary>
            /// The compiled validators, each given the cancellation token and producing its own independent task of a <c>ValidationState</c>.
            /// </summary>
            validators: (obj -> CancellationToken -> Task<ValidationState>) list
        }

    /// <summary>Lifts a synchronous property validator (<c>string -&gt; 'a -&gt; ValidationState</c>) to the asynchronous shape, so the two kinds can share one list.</summary>
    /// <param name="validator">A synchronous validator, e.g. <c>isNotEmpty</c>.</param>
    /// <param name="propertyName">The property reported in the errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <returns>The same validator returning a completed task.</returns>
    let toAsync (validator: string -> 'propertyType -> ValidationState) : string -> 'propertyType -> Task<ValidationState> =
        fun propertyName value -> Task.FromResult (validator propertyName value)

    /// <summary>
    /// Builds an asynchronous property validator from an asynchronous predicate (e.g. "is this e-mail free?"): the validation
    /// passes when the predicate yields <c>true</c>, and fails with the given message and error code otherwise.
    /// </summary>
    /// <param name="errorCode">The machine-readable code of the failure.</param>
    /// <param name="message">The human-readable message of the failure.</param>
    /// <param name="predicate">The asynchronous check; <c>true</c> means valid.</param>
    /// <param name="propertyName">The property reported in the errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; Task&lt;ValidationState&gt;</c> validator (property name, then value).</returns>
    let satisfiesAsync (errorCode: string) (message: string) (predicate: 'propertyType -> Task<bool>) : string -> 'propertyType -> Task<ValidationState> =
        fun propertyName value ->
            task {
                let! ok = predicate value
                return
                    if ok then Ok
                    else Errors [ { message = message; property = propertyName; errorCode = errorCode } ]
            }

    /// <summary>Lifts an asynchronous property validator that ignores cancellation to the token-aware shape used internally.</summary>
    let private lift (validator: string -> 'propertyType -> Task<ValidationState>) : string -> 'propertyType -> CancellationToken -> Task<ValidationState> =
        fun propertyName value _ -> validator propertyName value

    /// <summary>
    /// Builds an asynchronous property validator from an asynchronous predicate that receives the cancellation token
    /// (pass it to the I/O call, e.g. <c>http.GetAsync(url, token)</c>), for use in the <c>...Ct</c> operations
    /// (<c>validateAsyncCt</c>, <c>validateRequiredAsyncCt</c>, ...).
    /// </summary>
    /// <param name="errorCode">The machine-readable code of the failure.</param>
    /// <param name="message">The human-readable message of the failure.</param>
    /// <param name="predicate">The asynchronous check, given the value and the token; <c>true</c> means valid.</param>
    /// <param name="propertyName">The property reported in the errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <param name="token">The cancellation token of the run.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; CancellationToken -&gt; Task&lt;ValidationState&gt;</c> validator.</returns>
    let satisfiesAsyncCt (errorCode: string) (message: string) (predicate: 'propertyType -> CancellationToken -> Task<bool>) : string -> 'propertyType -> CancellationToken -> Task<ValidationState> =
        fun propertyName value token ->
            task {
                let! ok = predicate value token
                return
                    if ok then Ok
                    else Errors [ { message = message; property = propertyName; errorCode = errorCode } ]
            }

    /// <summary>
    /// Wraps an asynchronous property validator into the type-erased <c>obj -&gt; Task&lt;ValidationState&gt;</c> bound to a
    /// specific property (the asynchronous counterpart of the private <c>packageValidator</c>).
    /// </summary>
    let private packageAsyncValidator (propertyGetterExpr:Expression<Func<'targetType, 'propertyType>>) (validator:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>)) =
        let propertyName = propertyGetterExpr |> getPropertyPath
        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) (token: CancellationToken) -> validator propertyName (propertyGetter.Invoke(value :?> 'targetType)) token

    /// <summary>Asynchronous counterpart of <c>packageValidatorRequired</c>: <c>None</c> is itself the failure (the validator never runs).</summary>
    let private packageAsyncValidatorRequired (propertyGetterExpr:Expression<Func<'targetType, 'propertyType option>>) (validator:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>)) =
        let propertyName = propertyGetterExpr |> getPropertyPath
        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) (token: CancellationToken) ->
            match propertyGetter.Invoke(value :?> 'targetType) with
            | Some v -> validator propertyName v token
            | None -> Task.FromResult (Errors([{ errorCode="validatorRequired" ; property=propertyName ; message = "Option type is required" }]))

    /// <summary>Asynchronous counterpart of <c>packageValidatorUnrequired</c>: <c>None</c> passes without running the validator.</summary>
    let private packageAsyncValidatorUnrequired (propertyGetterExpr:Expression<Func<'targetType, 'propertyType option>>) (validator:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>)) =
        let propertyName = propertyGetterExpr |> getPropertyPath
        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) (token: CancellationToken) ->
            match propertyGetter.Invoke(value :?> 'targetType) with
            | Some v -> validator propertyName v token
            | None -> Task.FromResult Ok

    /// <summary>Asynchronous counterpart of <c>packageValidatorWithSingleCaseUnwrapper</c>.</summary>
    let private packageAsyncValidatorWithSingleCaseUnwrapper (propertyGetterExpr:Expression<Func<'targetType, 'wrappedPropertyType>>)
                                                             (unwrapper:'wrappedPropertyType -> 'propertyType)
                                                             (validator:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>)) =
        let propertyName = propertyGetterExpr |> getPropertyPath
        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) (token: CancellationToken) -> validator propertyName (unwrapper (propertyGetter.Invoke(value :?> 'targetType))) token

    /// <summary>Asynchronous counterpart of <c>packageValidatorWithUnwrapper</c>: a union case that does not match skips the validator.</summary>
    let private packageAsyncValidatorWithUnwrapper (propertyGetterExpr:Expression<Func<'targetType, 'wrappedPropertyType>>)
                                                   (unwrapper:'wrappedPropertyType -> MatchResult<'propertyType>)
                                                   (validator:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>)) =
        let propertyName = propertyGetterExpr |> getPropertyPath
        let propertyGetter = propertyGetterExpr.Compile()
        fun (value:obj) (token: CancellationToken) ->
            match unwrapper (propertyGetter.Invoke(value :?> 'targetType)) with
            | Unwrapped unwrappedValue -> validator propertyName unwrappedValue token
            | Ignore -> Task.FromResult Ok

    /// <summary>
    /// Computation-expression builder for ASYNCHRONOUS validators: the declared checks may be synchronous or return a
    /// <c>Task</c> (a database lookup, a web service), and they run CONCURRENTLY, at most <c>maxDegreeOfParallelism</c> at a time.
    /// On <c>Run</c> it produces an <see cref="AsyncValidator{T}"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Same outcome as the synchronous builder</b> for the same checks: every failing check is reported, and the
    /// errors are in DECLARATION order, never in completion order, whatever the timing.</para>
    /// <para>The checks must be safe to run concurrently (no unsynchronized shared state). An exception thrown by a check
    /// faults the task (unwrapped; the one of the earliest declared check). A cancelled token raises
    /// <c>OperationCanceledException</c>. A <c>null</c> record is reported as an <c>isNotNull</c> error.</para>
    /// <para>Available operations: <c>validate</c>, <c>validateWhen</c> (synchronous checks), <c>validateAsync</c>,
    /// <c>validateAsyncWhen</c>, <c>validateRecord</c>, <c>validateRecordAsync</c> (checks on the whole record).</para>
    /// </remarks>
    type AsyncValidatorBuilder<'targetType>(maxDegreeOfParallelism: int) =
        do if maxDegreeOfParallelism < 1 then invalidArg (nameof maxDegreeOfParallelism) "must be at least 1"

        /// <summary>Starts the computation expression with an empty list of declarations.</summary>
        member __.Yield (_: unit) : AsyncPropertyValidatorConfig list = []

        /// <summary>Compiles the declarations into the asynchronous validation function.</summary>
        /// <param name="config">The declarations accumulated by the CE.</param>
        /// <returns>A function from a record and a cancellation token to a task of the validation outcome.</returns>
        member __.Run (config: AsyncPropertyValidatorConfig list) : AsyncValidator<'targetType> =
            fun (record: 'targetType) (cancellationToken: CancellationToken) ->
                task {
                    let boxed = record :> obj
                    if isNull boxed then
                        return Errors [ { message = "Must not be null"; property = ""; errorCode = "isNotNull" } ]
                    else
                        // The checks that apply to this record, in declaration order.
                        let checks = [| for p in config do
                                            if p.predicate boxed then
                                                yield! p.validators |]
                        // Same engine (and guarantees) as ReturnsTask.traverseArrayParallel: bounded concurrency, results combined in
                        // index order, lowest-index exception, cancellation. Errors of every failing check are accumulated.
                        let! outcome =
                            ReturnsTask.traverseArrayParallelCancellable maxDegreeOfParallelism cancellationToken
                                (fun (check: obj -> CancellationToken -> Task<ValidationState>) (token: CancellationToken) ->
                                    task {
                                        let! state = check boxed token
                                        return toReturns state
                                    })
                                checks
                        return
                            match outcome with
                            | Success _ -> Ok
                            | Failure items -> Errors items
                }

        /// <summary>Declares synchronous validators for a property, always run.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The synchronous validators to run on the property's value.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validate")>]
        member this.validate (config: AsyncPropertyValidatorConfig list,
                              propertyGetter:Expression<Func<'targetType,'propertyType>>,
                              validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = validatorFunctions |> List.map (fun v -> packageAsyncValidator propertyGetter (lift (toAsync v)))
                }
            ]

        /// <summary>Declares synchronous validators for a property, run only when the record satisfies <paramref name="predicate"/>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateWhen")>]
        member this.validateWhen (config: AsyncPropertyValidatorConfig list,
                                  predicate:('targetType -> bool),
                                  propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                  validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [
                {
                    predicate  = packagePredicate predicate
                    validators = validatorFunctions |> List.map (fun v -> packageAsyncValidator propertyGetter (lift (toAsync v)))
                }
            ]

        /// <summary>Declares asynchronous validators for a property, always run (concurrently with the other declared checks).</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The asynchronous validators (see <see cref="satisfiesAsync"/>, <see cref="toAsync"/>).</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateAsync")>]
        member this.validateAsync (config: AsyncPropertyValidatorConfig list,
                                   propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                   validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = validatorFunctions |> List.map (fun v -> packageAsyncValidator propertyGetter (lift v))
                }
            ]

        /// <summary>Declares asynchronous validators for a property, run only when the record satisfies <paramref name="predicate"/> (otherwise not even started).</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateAsyncWhen")>]
        member this.validateAsyncWhen (config: AsyncPropertyValidatorConfig list,
                                       predicate:('targetType -> bool),
                                       propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                       validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [
                {
                    predicate  = packagePredicate predicate
                    validators = validatorFunctions |> List.map (fun v -> packageAsyncValidator propertyGetter (lift v))
                }
            ]

        /// <summary>Declares a synchronous check on the WHOLE record (e.g. a validator built with <c>createValidatorFor</c>, or a cross-field rule).</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="validator">The record-level check.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRecord")>]
        member this.validateRecord (config: AsyncPropertyValidatorConfig list, validator: 'targetType -> ValidationState) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = [ fun (record: obj) _ -> Task.FromResult (validator (record :?> 'targetType)) ]
                }
            ]

        /// <summary>Declares an asynchronous check on the WHOLE record (e.g. uniqueness against a database).</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="validator">The asynchronous record-level check.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRecordAsync")>]
        member this.validateRecordAsync (config: AsyncPropertyValidatorConfig list, validator: 'targetType -> Task<ValidationState>) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = [ fun (record: obj) _ -> validator (record :?> 'targetType) ]
                }
            ]

        // ---- option-typed properties: required / unrequired (same semantics as the synchronous DSL) ----

        /// <summary>Synchronous validators for a required (<c>option</c>) property: <c>None</c> is itself a failure; the validators run on the value when present.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequired")>]
        member this.validateRequired (config: AsyncPropertyValidatorConfig list,
                                      propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                      validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorRequired propertyGetter (lift (toAsync v))) } ]

        /// <summary>Synchronous validators for an optional (<c>option</c>) property: <c>None</c> passes; the validators run on the value when present.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequired")>]
        member this.validateUnrequired (config: AsyncPropertyValidatorConfig list,
                                        propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                        validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorUnrequired propertyGetter (lift (toAsync v))) } ]

        /// <summary>Conditional variant of <c>validateRequired</c>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequiredWhen")>]
        member this.validateRequiredWhen (config: AsyncPropertyValidatorConfig list,
                                          predicate:('targetType -> bool),
                                          propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                          validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = packagePredicate predicate
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorRequired propertyGetter (lift (toAsync v))) } ]

        /// <summary>Conditional variant of <c>validateUnrequired</c>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequiredWhen")>]
        member this.validateUnrequiredWhen (config: AsyncPropertyValidatorConfig list,
                                            predicate:('targetType -> bool),
                                            propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                            validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = packagePredicate predicate
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorUnrequired propertyGetter (lift (toAsync v))) } ]

        /// <summary>Asynchronous validators for a required (<c>option</c>) property: <c>None</c> is itself a failure and the checks are not started.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequiredAsync")>]
        member this.validateRequiredAsync (config: AsyncPropertyValidatorConfig list,
                                           propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                           validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorRequired propertyGetter (lift v)) } ]

        /// <summary>Asynchronous validators for an optional (<c>option</c>) property: <c>None</c> passes and the checks are not started.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequiredAsync")>]
        member this.validateUnrequiredAsync (config: AsyncPropertyValidatorConfig list,
                                             propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                             validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorUnrequired propertyGetter (lift v)) } ]

        /// <summary>Conditional variant of <c>validateRequiredAsync</c>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequiredAsyncWhen")>]
        member this.validateRequiredAsyncWhen (config: AsyncPropertyValidatorConfig list,
                                               predicate:('targetType -> bool),
                                               propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                               validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = packagePredicate predicate
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorRequired propertyGetter (lift v)) } ]

        /// <summary>Conditional variant of <c>validateUnrequiredAsync</c>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the optional property.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequiredAsyncWhen")>]
        member this.validateUnrequiredAsyncWhen (config: AsyncPropertyValidatorConfig list,
                                                 predicate:('targetType -> bool),
                                                 propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                                 validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = packagePredicate predicate
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorUnrequired propertyGetter (lift v)) } ]

        // ---- union-typed properties (same semantics as the synchronous DSL) ----

        /// <summary>Synchronous validators for a property wrapped in a single-case union, unwrapped before validating.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Extracts the underlying value.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateSingleCaseUnion")>]
        member this.validateSingleCaseUnion (config: AsyncPropertyValidatorConfig list,
                                             propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                             (unwrapper:'wrappedPropertyType -> 'propertyType),
                                             validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorWithSingleCaseUnwrapper propertyGetter unwrapper (lift (toAsync v))) } ]

        /// <summary>Synchronous validators for a property wrapped in a multi-case union: validated only when the case matches (<c>Unwrapped</c>), skipped on <c>Ignore</c>.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Attempts to unwrap the relevant case.</param>
        /// <param name="validatorFunctions">The synchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnion")>]
        member this.validateUnion (config: AsyncPropertyValidatorConfig list,
                                   propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                   (unwrapper:'wrappedPropertyType -> MatchResult<'propertyType>),
                                   validatorFunctions:(string -> 'propertyType -> ValidationState) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorWithUnwrapper propertyGetter unwrapper (lift (toAsync v))) } ]

        /// <summary>Asynchronous validators for a property wrapped in a single-case union, unwrapped before validating.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Extracts the underlying value.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateSingleCaseUnionAsync")>]
        member this.validateSingleCaseUnionAsync (config: AsyncPropertyValidatorConfig list,
                                                  propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                                  (unwrapper:'wrappedPropertyType -> 'propertyType),
                                                  validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorWithSingleCaseUnwrapper propertyGetter unwrapper (lift v)) } ]

        /// <summary>Asynchronous validators for a property wrapped in a multi-case union: started only when the case matches.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the wrapped property.</param>
        /// <param name="unwrapper">Attempts to unwrap the relevant case.</param>
        /// <param name="validatorFunctions">The asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnionAsync")>]
        member this.validateUnionAsync (config: AsyncPropertyValidatorConfig list,
                                        propertyGetter:Expression<Func<'targetType,'wrappedPropertyType>>,
                                        (unwrapper:'wrappedPropertyType -> MatchResult<'propertyType>),
                                        validatorFunctions:(string -> 'propertyType -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (fun v -> packageAsyncValidatorWithUnwrapper propertyGetter unwrapper (lift v)) } ]

    // ---- nested (child) asynchronous validators ----

        // ---- Token-aware operations: the check receives the CancellationToken of the validation run ----
        // The token is cancelled when the caller cancels, or when another check raises an exception (the run is then going to
        // fault, so the checks still running are told to stop). Pass it to the I/O call so that it stops early.

        /// <summary>Like <c>validateAsync</c>, but each validator also receives the <c>CancellationToken</c> of the run (see <see cref="satisfiesAsyncCt"/>).</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The token-aware asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateAsyncCt")>]
        member this.validateAsyncCt (config: AsyncPropertyValidatorConfig list,
                                     propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                     validatorFunctions:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>) list) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = validatorFunctions |> List.map (packageAsyncValidator propertyGetter)
                }
            ]

        /// <summary>Like <c>validateAsyncWhen</c>, with token-aware validators.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="predicate">Whether the validators apply to the record.</param>
        /// <param name="propertyGetter">Quoted expression selecting the property.</param>
        /// <param name="validatorFunctions">The token-aware asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateAsyncWhenCt")>]
        member this.validateAsyncWhenCt (config: AsyncPropertyValidatorConfig list,
                                         predicate:('targetType -> bool),
                                         propertyGetter:Expression<Func<'targetType,'propertyType>>,
                                         validatorFunctions:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>) list) =
            config @ [
                {
                    predicate  = packagePredicate predicate
                    validators = validatorFunctions |> List.map (packageAsyncValidator propertyGetter)
                }
            ]

        /// <summary>Like <c>validateRequiredAsync</c>, with token-aware validators.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the <c>option</c> property.</param>
        /// <param name="validatorFunctions">The token-aware asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRequiredAsyncCt")>]
        member this.validateRequiredAsyncCt (config: AsyncPropertyValidatorConfig list,
                                             propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                             validatorFunctions:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (packageAsyncValidatorRequired propertyGetter) } ]

        /// <summary>Like <c>validateUnrequiredAsync</c>, with token-aware validators.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="propertyGetter">Quoted expression selecting the <c>option</c> property.</param>
        /// <param name="validatorFunctions">The token-aware asynchronous validators.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateUnrequiredAsyncCt")>]
        member this.validateUnrequiredAsyncCt (config: AsyncPropertyValidatorConfig list,
                                               propertyGetter:Expression<Func<'targetType,'propertyType option>>,
                                               validatorFunctions:(string -> 'propertyType -> CancellationToken -> Task<ValidationState>) list) =
            config @ [ { predicate = (fun _ -> true)
                         validators = validatorFunctions |> List.map (packageAsyncValidatorUnrequired propertyGetter) } ]

        /// <summary>Like <c>validateRecordAsync</c>: an asynchronous check on the WHOLE record that receives the <c>CancellationToken</c> of the run.</summary>
        /// <param name="config">The declarations so far.</param>
        /// <param name="validator">The token-aware record-level check.</param>
        /// <returns>The declarations so far, followed by the new rule.</returns>
        [<CustomOperation("validateRecordAsyncCt")>]
        member this.validateRecordAsyncCt (config: AsyncPropertyValidatorConfig list, validator: 'targetType -> CancellationToken -> Task<ValidationState>) =
            config @ [
                {
                    predicate  = (fun _ -> true)
                    validators = [ fun (record: obj) (token: CancellationToken) -> validator (record :?> 'targetType) token ]
                }
            ]


    // Prefixes every error's property with the parent path; an empty child path (e.g. a null child) means "the child itself".
    /// <summary>Prefixes the property path of every error with the parent path.</summary>
    /// <param name="propertyPath">Parent path.</param>
    /// <param name="state">Child validation outcome.</param>
    /// <returns>The outcome with prefixed paths.</returns>
    let private prefixErrors (propertyPath: string) (state: ValidationState) =
        match state with
        | Ok -> Ok
        | Errors items ->
            Errors (items |> List.map (fun item ->
                        if String.IsNullOrEmpty item.property then { item with property = propertyPath }
                        else { item with property = sprintf "%s.%s" propertyPath item.property }))

    /// <summary>
    /// Runs a nested ASYNCHRONOUS validator (built with <see cref="createAsyncValidatorFor"/>) on a child value, prefixing the
    /// property path of every error with the current path (<c>"Address.City"</c>); a <c>null</c> child is reported under the
    /// child's own path. For use inside <c>validateAsync</c> / <c>validateRequiredAsync</c> ...
    /// </summary>
    /// <remarks>The nested validator runs with <c>CancellationToken.None</c> (a property check has no token): cancelling the
    /// parent stops it from starting further checks, but a nested validator already running finishes.</remarks>
    /// <param name="validatorFunc">The nested asynchronous validator.</param>
    /// <param name="propertyPath">Property path of the child, prefixed to its errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; Task&lt;ValidationState&gt;</c> validator (property path, then value).</returns>
    let withAsyncValidator (validatorFunc: AsyncValidator<'validatorTargetType>) : string -> 'validatorTargetType -> Task<ValidationState> =
        fun propertyPath value ->
            task {
                let! state = validatorFunc value CancellationToken.None
                return prefixErrors propertyPath state
            }

    /// <summary>Like <see cref="withAsyncValidator"/>, but the nested validator runs only when <paramref name="predicate"/> holds for the value (otherwise it is a pass and nothing is started).</summary>
    /// <param name="predicate">Condition gating the nested validator.</param>
    /// <param name="validatorFunc">The nested asynchronous validator.</param>
    /// <param name="propertyPath">Property path of the child, prefixed to its errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <returns>A <c>string -&gt; 'a -&gt; Task&lt;ValidationState&gt;</c> validator (property path, then value).</returns>
    let withAsyncValidatorWhen (predicate: 'validatorTargetType -> bool) (validatorFunc: AsyncValidator<'validatorTargetType>) : string -> 'validatorTargetType -> Task<ValidationState> =
        fun propertyPath value ->
            if predicate value then withAsyncValidator validatorFunc propertyPath value
            else Task.FromResult Ok

    /// <summary>
    /// Like <see cref="withAsyncValidator"/>, but the nested validator receives the <c>CancellationToken</c> of the run, so
    /// cancelling the parent also interrupts the nested checks. For use inside <c>validateAsyncCt</c> / <c>validateRequiredAsyncCt</c> ...
    /// </summary>
    /// <param name="validatorFunc">The nested asynchronous validator.</param>
    /// <param name="propertyPath">Property path of the child, prefixed to its errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <param name="token">The cancellation token of the run.</param>
    /// <returns>A token-aware validator (property path, value, token).</returns>
    let withAsyncValidatorCt (validatorFunc: AsyncValidator<'validatorTargetType>) : string -> 'validatorTargetType -> CancellationToken -> Task<ValidationState> =
        fun propertyPath value token ->
            task {
                let! state = validatorFunc value token
                return prefixErrors propertyPath state
            }

    /// <summary>Like <see cref="withAsyncValidatorCt"/>, but the nested validator runs only when <paramref name="predicate"/> holds for the value.</summary>
    /// <param name="predicate">Condition gating the nested validator.</param>
    /// <param name="validatorFunc">The nested asynchronous validator.</param>
    /// <param name="propertyPath">Property path of the child, prefixed to its errors.</param>
    /// <param name="value">The value to validate.</param>
    /// <param name="token">The cancellation token of the run.</param>
    /// <returns>A token-aware validator (property path, value, token).</returns>
    let withAsyncValidatorWhenCt (predicate: 'validatorTargetType -> bool) (validatorFunc: AsyncValidator<'validatorTargetType>) : string -> 'validatorTargetType -> CancellationToken -> Task<ValidationState> =
        fun propertyPath value token ->
            if predicate value then withAsyncValidatorCt validatorFunc propertyPath value token
            else Task.FromResult Ok

    /// <summary>
    /// Asynchronous counterpart of <c>eachItemWith</c>: runs the asynchronous validator <paramref name="validatorFunc"/> on EVERY item of a
    /// sequence property, at most <paramref name="maxDegreeOfParallelism"/> items at once, and reports every item's errors with the
    /// property path prefixed by the item's index (<c>"Items.[2].Sku"</c>), in item order (never in completion order). A <c>null</c> item
    /// is reported as <c>"Items.[2]"</c>. For use inside <c>validateAsyncCt</c> / <c>validateRequiredAsyncCt</c> ...
    /// </summary>
    /// <remarks>The token of the run reaches every item. The concurrency of the items and that of the checks inside each item's
    /// validator multiply: with 8 items at once and 8 checks each, up to 64 checks can be in flight. A <c>null</c> sequence passes
    /// (as in <c>eachItemWith</c>).</remarks>
    /// <param name="maxDegreeOfParallelism">How many items may be validated at the same time (at least 1).</param>
    /// <param name="validatorFunc">The asynchronous validator of one item (built with <c>createAsyncValidatorFor</c>).</param>
    /// <returns>A token-aware validator (property name, sequence, token).</returns>
    let eachItemWithAsync (maxDegreeOfParallelism: int) (validatorFunc: AsyncValidator<'validatorTargetType>) : string -> seq<'validatorTargetType> -> CancellationToken -> Task<ValidationState> =
        if maxDegreeOfParallelism < 1 then invalidArg (nameof maxDegreeOfParallelism) "must be at least 1"
        fun propertyName items token ->
            if isNull (box items) then Task.FromResult Ok
            else
                task {
                    let indexed = items |> Seq.mapi (fun index item -> index, item) |> Array.ofSeq
                    let! outcome =
                        ReturnsTask.traverseArrayParallelCancellable maxDegreeOfParallelism token
                            (fun (index: int, item: 'validatorTargetType) (itemToken: CancellationToken) ->
                                task {
                                    let! state = validatorFunc item itemToken
                                    return
                                        match state with
                                        | Ok -> Returns.ok ()
                                        | Errors errors ->
                                            Failure (errors |> List.map (fun error ->
                                                        if String.IsNullOrEmpty error.property then { error with property = sprintf "%s.[%d]" propertyName index }
                                                        else { error with property = sprintf "%s.[%d].%s" propertyName index error.property }))
                                })
                            indexed
                    return
                        match outcome with
                        | Success _ -> Ok
                        | Failure errors -> Errors errors
                }

    /// <summary>
    /// Entry point of the asynchronous validation DSL, with the default degree of parallelism (8 concurrent checks):
    /// <c>createAsyncValidatorFor&lt;Person&gt;() { validateAsync (fun p -&gt; p.Email) [ satisfiesAsync "emailFree" "E-mail already used" isFree ] }</c>.
    /// </summary>
    /// <typeparam name="targetType">The record type the resulting validator validates.</typeparam>
    /// <returns>A fresh <c>AsyncValidatorBuilder</c>.</returns>
    let createAsyncValidatorFor<'targetType>() =
        AsyncValidatorBuilder<'targetType>(8)

    /// <summary>Like <see cref="createAsyncValidatorFor"/> with an explicit limit on concurrent checks.</summary>
    /// <param name="maxDegreeOfParallelism">How many checks may run at the same time (at least 1; 1 makes them run one after the other).</param>
    /// <typeparam name="targetType">The record type the resulting validator validates.</typeparam>
    /// <returns>A fresh <c>AsyncValidatorBuilder</c>.</returns>
    let createAsyncValidatorWith<'targetType> (maxDegreeOfParallelism: int) =
        AsyncValidatorBuilder<'targetType>(maxDegreeOfParallelism)

    /// <summary>Asynchronous <see cref="toReturns"/>.</summary>
    /// <param name="state">The task of a validation outcome.</param>
    /// <returns>A task of a Success of unit, or of a Failure with every <c>ValidationItem</c>.</returns>
    let toReturnsAsync (state: Task<ValidationState>) : Task<Returns<unit, ValidationItem>> =
        task {
            let! s = state
            return toReturns s
        }

    /// <summary>Asynchronous <see cref="toReturnsWith"/>.</summary>
    /// <param name="value">The value returned when validation passed.</param>
    /// <param name="state">The task of a validation outcome.</param>
    /// <returns>A task of a Success of <paramref name="value"/>, or of a Failure with every <c>ValidationItem</c>.</returns>
    let toReturnsWithAsync (value: 'value) (state: Task<ValidationState>) : Task<Returns<'value, ValidationItem>> =
        task {
            let! s = state
            return toReturnsWith value s
        }
