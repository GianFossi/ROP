// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of main flanges: with and without hub (straight, single or double slope), butt-welded, slip-on and socket-welded.
//
// REVISIONS:
//
// 27/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

#load "Common.fsx"

open System
open ROP
open ROP.Validation
open PressureVessels.Common

// ------------------------------------------------------------------------------------------------------ //

/// <summary>The hub of a flange. The thicknesses are g0 at the thin end (where the pipe or shell is attached) and g1 at the flange face.</summary>
type Hub =
    /// <summary>A plain ring, no hub.</summary>
    | NoHub
    /// <summary>A straight hub (g1 = g0) of the given length.</summary>
    | StraightHub of g0: float * length: float
    /// <summary>A hub with one slope from g0 to g1 over the length.</summary>
    | SingleSlopeHub of g0: float * g1: float * length: float
    /// <summary>A hub with two slopes: g0 to the middle thickness over the first length, then to g1 over the second.</summary>
    | DoubleSlopeHub of g0: float * gMiddle: float * g1: float * firstLength: float * secondLength: float

/// <summary>How the flange is attached to the pipe or to the shell.</summary>
type FlangeAttachment =
    /// <summary>Butt weld; the argument is the inside diameter of the part it is welded to.</summary>
    | ButtWeld of attachedInsideDiameter: float
    /// <summary>The pipe slides into the bore and is fillet-welded; the argument is the outside diameter of the pipe.</summary>
    | SlipOn of pipeOutsideDiameter: float
    /// <summary>The pipe sits in a socket; the arguments are the outside diameter of the pipe and the depth of the socket.</summary>
    | SocketWeld of pipeOutsideDiameter: float * socketDepth: float

/// <summary>A main flange with its bolting. Lengths in mm.</summary>
type Flange =
    { /// <summary>Outside diameter (A in the codes).</summary>
      OutsideDiameter: float
      /// <summary>Bore (B).</summary>
      Bore: float
      /// <summary>Bolt circle diameter (C).</summary>
      BoltCircle: float
      /// <summary>Diameter at which the gasket load acts (G).</summary>
      GasketDiameter: float
      /// <summary>Thickness of the ring (t).</summary>
      Thickness: float
      /// <summary>Number of bolts.</summary>
      BoltCount: int
      /// <summary>Nominal diameter of a bolt.</summary>
      BoltDiameter: float
      /// <summary>Diameter of a bolt hole.</summary>
      HoleDiameter: float
      /// <summary>Gasket factor m of the gasket (ASME VIII-1 Table 2-5.1), needed for the maximum bolt spacing.</summary>
      GasketFactor: float
      /// <summary>The hub.</summary>
      Hub: Hub
      /// <summary>The attachment.</summary>
      Attachment: FlangeAttachment }

/// <summary>The thickness of the hub at the flange face (g1), 0 when there is no hub.</summary>
/// <param name="hub">The hub.</param>
/// <returns>The thickness g1.</returns>
let hubBaseThickness (hub: Hub) =
    match hub with
    | NoHub -> 0.0
    | StraightHub (g0, _) -> g0
    | SingleSlopeHub (_, g1, _) -> g1
    | DoubleSlopeHub (_, _, g1, _, _) -> g1

/// <summary>Checks the dimensions of the hub.</summary>
/// <param name="flange">The flange.</param>
/// <returns>The validation of the hub.</returns>
let validateHub (flange: Flange) =
    // One slope: the thickness grows from g0 to g1, and the taper is customarily not steeper than 1:3 (check ASME VIII-1 App. 2 and EN 1591-1).
    let slope g0 g1 length = if length > 0.0 then (g1 - g0) / length else infinity
    match flange.Hub with
    | NoHub -> valid
    | StraightHub (g0, length) -> mustHold "Hub" "hubPositive" "A straight hub needs g0 and a length greater than 0" (fun _ -> g0 > 0.0 && length > 0.0) flange
    | SingleSlopeHub (g0, g1, length) ->
        mustHold "Hub" "hubPositive" "A sloped hub needs g0, g1 greater than 0, g1 not less than g0, and a length greater than 0" (fun _ -> g0 > 0.0 && g1 >= g0 && length > 0.0) flange
        |> Returns.bind (fun () -> advise "Hub" "hubSlope" "Hub taper steeper than 1:3" (fun _ -> slope g0 g1 length <= 1.0 / 3.0) flange)
    | DoubleSlopeHub (g0, gm, g1, first, second) ->
        mustHold "Hub" "hubPositive" "A double-slope hub needs g0 <= gMiddle <= g1, and two lengths greater than 0" (fun _ -> g0 > 0.0 && gm >= g0 && g1 >= gm && first > 0.0 && second > 0.0) flange
        |> Returns.bind (fun () -> advise "Hub" "hubSlope" "A hub slope steeper than 1:3" (fun _ -> slope g0 gm first <= 1.0 / 3.0 && slope gm g1 second <= 1.0 / 3.0) flange)

/// <summary>Checks the attachment against the bore and the hub.</summary>
/// <param name="flange">The flange.</param>
/// <returns>The validation of the attachment.</returns>
let validateAttachment (flange: Flange) =
    match flange.Attachment with
    | ButtWeld attached ->
        // A weld-neck flange has a hub, and its bore matches the part it is welded to (1.5 mm customary tolerance).
        mustHold "Hub" "weldNeckNeedsHub" "A butt-welded flange has a hub" (fun f -> f.Hub <> NoHub) flange
        |> Returns.bind (fun () -> advise "Bore" "boreMatches" "The bore differs from the inside diameter of the part it is welded to by more than 1.5 mm" (fun f -> abs (f.Bore - attached) <= 1.5) flange)
    | SlipOn pipe -> mustHold "Bore" "slipOnBore" "The bore must be larger than the pipe, and by less than 3 mm for the fillet weld to reach" (fun f -> f.Bore > pipe && f.Bore - pipe <= 3.0) flange
    | SocketWeld (pipe, depth) ->
        mustHold "Bore" "socketBore" "The socket must be larger than the pipe" (fun f -> f.Bore > pipe) flange
        |> Returns.bind (fun () -> mustHold "Attachment" "socketDepth" "The socket depth must be greater than 0 and less than the thickness" (fun f -> depth > 0.0 && depth < f.Thickness) flange)

/// <summary>Builds the validator of a flange for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a flange to its validation.</returns>
let flangeValidator (code: Code) =
    createValidatorFor<Flange>() {
        validate (fun f -> f.OutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun f -> f.Bore) [ isGreaterThan 0.0 ]
        validate (fun f -> f.Thickness) [ isGreaterThan 0.0 ]
        validate (fun f -> f.BoltCount) [ isGreaterThanOrEqualTo 4 ]
        validate (fun f -> f.BoltDiameter) [ isGreaterThan 0.0 ]
        validate (fun f -> f.GasketFactor) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun f -> f) [
            // The diameters must nest: bore, hub, gasket, bolts, outside.
            withFunction (mustHold "Bore" "diametersNest" "The diameters must grow from the bore to the gasket, the bolt circle and the outside diameter" (fun f -> f.Bore < f.GasketDiameter && f.GasketDiameter < f.BoltCircle && f.BoltCircle < f.OutsideDiameter))
            // The hole must clear the bolt, and not be loose.
            withFunction (mustHold "HoleDiameter" "holeClearsBolt" "The hole must be larger than the bolt" (fun f -> f.HoleDiameter > f.BoltDiameter))
            withFunction (advise "HoleDiameter" "holeLoose" "The hole is more than 6 mm larger than the bolt" (fun f -> f.HoleDiameter <= f.BoltDiameter + 6.0))
            // The hub and the holes must not collide, and the holes must be inside the outside diameter.
            withFunction (mustHold "BoltCircle" "hubClearsBolts" "The hub reaches the bolt holes" (fun f -> f.Bore / 2.0 + hubBaseThickness f.Hub < (f.BoltCircle - f.HoleDiameter) / 2.0))
            withFunction (mustHold "OutsideDiameter" "holesInside" "The bolt holes break out of the outside diameter" (fun f -> f.BoltCircle + f.HoleDiameter < f.OutsideDiameter))
            withFunction (advise "OutsideDiameter" "edgeDistance" "Less than one hole diameter between the hole and the outside diameter" (fun f -> (f.OutsideDiameter - f.BoltCircle - f.HoleDiameter) / 2.0 >= f.HoleDiameter))
            // Bolt spacing: no tighter than two bolt diameters (room for the wrench, customary; the real minimum comes from the wrench
            // table), no wider than the limit of ASME VIII-1 App. 2 (2-5(e)): 2 d + 6 t / (m + 0.5). The EN 13445-3 clause 11 flange rules do not
            // use this limit, they check the flange by the load at the gasket.
            withFunction (advise "BoltCount" "boltSpacingMin" "Bolts closer than two bolt diameters" (fun f -> boltPitch f.BoltCircle f.BoltCount >= 2.0 * f.BoltDiameter))
            withFunction (fun f ->
                match code with
                | Asme -> advise "BoltCount" "boltSpacingMax" "Bolts further apart than 2d + 6t/(m + 0.5) (ASME VIII-1 App. 2)" (fun f -> boltPitch f.BoltCircle f.BoltCount <= 2.0 * f.BoltDiameter + 6.0 * f.Thickness / (f.GasketFactor + 0.5)) f
                | En13445 -> valid)
            withFunction (advise "BoltCount" "boltMultipleOfFour" "The number of bolts is not a multiple of four" (fun f -> f.BoltCount % 4 = 0))
            withFunction validateHub
            withFunction validateAttachment
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A weld neck flange for a 305 mm bore (invented dimensions, not a standard flange): 16 bolts of 27 mm in 30 mm holes.</summary>
let weldNeck =
    { OutsideDiameter = 560.0; Bore = 305.0; BoltCircle = 450.0; GasketDiameter = 365.0; Thickness = 56.0; BoltCount = 16; BoltDiameter = 27.0; HoleDiameter = 30.0
      GasketFactor = 3.0; Hub = SingleSlopeHub (12.0, 30.0, 70.0); Attachment = ButtWeld 305.0 }

show "ASME, weld neck, single slope" (flangeValidator Asme weldNeck)
show "EN 13445, weld neck, single slope" (flangeValidator En13445 weldNeck)
show "weld neck, straight hub" (flangeValidator Asme { weldNeck with Hub = StraightHub (14.0, 60.0) })
show "weld neck, double slope" (flangeValidator Asme { weldNeck with Hub = DoubleSlopeHub (12.0, 20.0, 30.0, 45.0, 45.0) })
show "weld neck without a hub" (flangeValidator Asme { weldNeck with Hub = NoHub })
show "slip-on, no hub" (flangeValidator Asme { weldNeck with Hub = NoHub; Attachment = SlipOn 303.0 })
show "slip-on, pipe too small for the bore" (flangeValidator Asme { weldNeck with Hub = NoHub; Attachment = SlipOn 290.0 })
show "socket weld, depth 12" (flangeValidator Asme { weldNeck with Hub = NoHub; Attachment = SocketWeld (300.0, 12.0) })
show "hub reaches the bolt holes" (flangeValidator Asme { weldNeck with Hub = SingleSlopeHub (12.0, 80.0, 300.0) })
show "28 bolts, too close" (flangeValidator Asme { weldNeck with BoltCount = 28 })
show "steep hub" (flangeValidator Asme { weldNeck with Hub = SingleSlopeHub (12.0, 40.0, 40.0) })
