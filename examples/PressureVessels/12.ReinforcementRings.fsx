// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of reinforcement rings (pads) around an opening in a shell: size, thickness and limit of reinforcement.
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

/// <summary>An opening in a cylindrical shell with a reinforcement ring and a nozzle neck. Lengths in mm.</summary>
type ReinforcedOpening =
    { /// <summary>Inside diameter of the shell, corroded condition.</summary>
      ShellDiameter: float
      /// <summary>Thickness of the shell, corroded condition.</summary>
      ShellThickness: float
      /// <summary>Finished diameter of the opening (inside diameter of the neck, corroded).</summary>
      OpeningDiameter: float
      /// <summary>Thickness of the nozzle neck, corroded condition.</summary>
      NeckThickness: float
      /// <summary>Outside diameter of the ring.</summary>
      RingOutsideDiameter: float
      /// <summary>Thickness of the ring.</summary>
      RingThickness: float
      /// <summary>Diameter of the tell-tale hole of the ring (0 when there is none).</summary>
      TellTaleDiameter: float }

/// <summary>The limit of reinforcement measured along the shell from the axis of the opening (ASME VIII-1 UG-40(b)(1)): the larger of the
/// diameter of the opening and the sum of the radius of the opening, the neck thickness and the shell thickness.</summary>
/// <param name="o">The opening.</param>
/// <returns>The distance, on each side of the axis.</returns>
let limitAlongShell (o: ReinforcedOpening) =
    max o.OpeningDiameter (o.OpeningDiameter / 2.0 + o.NeckThickness + o.ShellThickness)

/// <summary>Builds the validator of a reinforced opening for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from an opening to its validation.</returns>
let reinforcementValidator (code: Code) =
    createValidatorFor<ReinforcedOpening>() {
        validate (fun o -> o.ShellDiameter) [ isGreaterThan 0.0 ]
        validate (fun o -> o.ShellThickness) [ isGreaterThan 0.0 ]
        validate (fun o -> o.OpeningDiameter) [ isGreaterThan 0.0 ]
        validate (fun o -> o.NeckThickness) [ isGreaterThan 0.0 ]
        validate (fun o -> o.RingThickness) [ isGreaterThan 0.0 ]
        validate (fun o -> o.TellTaleDiameter) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun o -> o) [
            // The ring must surround the neck: its outside diameter exceeds the outside diameter of the neck.
            withFunction (mustHold "RingOutsideDiameter" "ringSurroundsNeck" "The ring must be larger than the outside diameter of the neck"
                            (fun o -> o.RingOutsideDiameter > o.OpeningDiameter + 2.0 * o.NeckThickness))
            // The opening must be smaller than the shell.
            withFunction (mustHold "OpeningDiameter" "openingInShell" "The opening must be smaller than the shell" (fun o -> o.OpeningDiameter + 2.0 * o.NeckThickness < o.ShellDiameter))
            // A tell-tale hole must be smaller than the ring is wide.
            withFunction (mustHold "TellTaleDiameter" "tellTaleFits" "The tell-tale hole must be smaller than the width of the ring"
                            (fun o -> o.TellTaleDiameter < (o.RingOutsideDiameter - o.OpeningDiameter - 2.0 * o.NeckThickness) / 2.0))
            // ASME limit of reinforcement: the part of the ring beyond the limit does not count. EN 13445-3 clause 9 has its own limits
            // (written with the mean diameters of the shell), not encoded here: the warning only says so.
            withFunction (fun o ->
                match code with
                | Asme -> advise "RingOutsideDiameter" "beyondLimit" "The ring goes beyond the limit of reinforcement UG-40(b)(1): the part outside does not count" (fun o -> o.RingOutsideDiameter / 2.0 <= limitAlongShell o) o
                | En13445 -> advise "RingOutsideDiameter" "limitNotEncoded" "The limit of reinforcement of EN 13445-3 clause 9 is not encoded in this example" (fun _ -> false) o)
            // A ring much thicker than the shell is not welded with the usual details; a ring thinner than half is of little use.
            withFunction (advise "RingThickness" "ringThickness" "Ring thickness outside half to once and a half the shell thickness" (fun o -> o.RingThickness >= 0.5 * o.ShellThickness && o.RingThickness <= 1.5 * o.ShellThickness))
            withFunction (advise "TellTaleDiameter" "noTellTale" "A ring without tell-tale hole cannot be tested for leaks" (fun o -> o.TellTaleDiameter > 0.0))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 300 mm opening in a 20 mm shell, with a 20 mm ring.</summary>
let good = { ShellDiameter = 2400.0; ShellThickness = 20.0; OpeningDiameter = 300.0; NeckThickness = 12.0; RingOutsideDiameter = 560.0; RingThickness = 20.0; TellTaleDiameter = 8.0 }

show "ASME, ring within the limit" (reinforcementValidator Asme good)
show "EN 13445" (reinforcementValidator En13445 good)
show "ring beyond the limit" (reinforcementValidator Asme { good with RingOutsideDiameter = 800.0 })
show "ring smaller than the neck" (reinforcementValidator Asme { good with RingOutsideDiameter = 320.0 })
show "no tell-tale hole, thin ring" (reinforcementValidator Asme { good with TellTaleDiameter = 0.0; RingThickness = 6.0 })
show "opening as large as the shell" (reinforcementValidator Asme { good with OpeningDiameter = 2500.0; RingOutsideDiameter = 2700.0 })
printfn "Limit of reinforcement along the shell: %.0f mm on each side" (limitAlongShell good)
