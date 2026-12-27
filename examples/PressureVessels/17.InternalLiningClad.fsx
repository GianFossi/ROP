// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of internal metallic lining: integral cladding and weld overlay.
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

/// <summary>The kind of internal metallic lining.</summary>
type Lining =
    /// <summary>Integral cladding (roll bonded, explosion bonded) with the thickness of the clad layer.</summary>
    | IntegralClad of thickness: float
    /// <summary>Weld overlay with the finished thickness after machining, and the number of layers.</summary>
    | WeldOverlay of finishedThickness: float * layers: int

/// <summary>A lined shell or head. Lengths in mm.</summary>
type LinedWall =
    { /// <summary>Inside diameter of the base metal, before the lining.</summary>
      BaseInsideDiameter: float
      /// <summary>Thickness of the base metal, corroded condition.</summary>
      BaseThickness: float
      /// <summary>The lining.</summary>
      Lining: Lining
      /// <summary>Thickness lost by corrosion and wear in the life of the lining.</summary>
      CorrosionAllowance: float
      /// <summary>Smallest inside diameter the process or the internals need after the lining.</summary>
      MinimumFinishedDiameter: float }

/// <summary>The thickness of the lining.</summary>
/// <param name="lining">The lining.</param>
/// <returns>The thickness.</returns>
let liningThickness (lining: Lining) = match lining with IntegralClad t -> t | WeldOverlay (t, _) -> t

/// <summary>The validator of a lined wall.</summary>
let liningValidator =
    createValidatorFor<LinedWall>() {
        validate (fun w -> w.BaseInsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun w -> w.BaseThickness) [ isGreaterThan 0.0 ]
        validate (fun w -> w.CorrosionAllowance) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun w -> w) [
            withFunction (mustHold "Lining" "liningPositive" "The lining must have a thickness greater than 0" (fun w -> liningThickness w.Lining > 0.0))
            // The lining takes room from the inside diameter, and the lining is not the structure: it must be thinner than the wall.
            withFunction (mustHold "Lining" "thinnerThanBase" "The lining must be thinner than the base metal" (fun w -> liningThickness w.Lining < w.BaseThickness))
            withFunction (mustHold "MinimumFinishedDiameter" "finishedDiameter" "The inside diameter left by the lining is below the minimum needed"
                            (fun w -> w.BaseInsideDiameter - 2.0 * liningThickness w.Lining >= w.MinimumFinishedDiameter))
            // The lining must survive the corrosion: the thickness left must stay positive, and a clad is customarily not corroded beyond what is left.
            withFunction (mustHold "CorrosionAllowance" "liningSurvives" "The corrosion allowance consumes the whole lining" (fun w -> w.CorrosionAllowance < liningThickness w.Lining))
            withFunction (fun w ->
                match w.Lining with
                | IntegralClad t -> advise "Lining" "cladProportion" "Clad thicker than 20 % of the total thickness (common range up to 20 %)" (fun w -> t <= 0.2 * (w.BaseThickness + t)) w
                | WeldOverlay (finished, layers) ->
                    // A weld overlay has at least one layer; the finished thickness of a one-layer overlay is thin (about 3 mm), and the first
                    // layer is diluted by the base metal, so two layers are customary where the chemistry matters.
                    mustHold "Lining" "overlayLayers" "A weld overlay needs at least one layer" (fun _ -> layers >= 1) w
                    |> Returns.bind (fun () -> advise "Lining" "overlayThickness" "Finished overlay thickness below 3 mm (customary minimum)" (fun _ -> finished >= 3.0) w)
                    |> Returns.bind (fun () -> advise "Lining" "overlayLayersCustomary" "A single-layer overlay thicker than 6 mm" (fun _ -> layers >= 2 || finished <= 6.0) w))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A wall of 40 mm with a clad of 3 mm.</summary>
let clad = { BaseInsideDiameter = 2000.0; BaseThickness = 40.0; Lining = IntegralClad 3.0; CorrosionAllowance = 1.0; MinimumFinishedDiameter = 1980.0 }

show "integral clad 3 mm" (liningValidator clad)
show "weld overlay, 2 layers, 4 mm" (liningValidator { clad with Lining = WeldOverlay (4.0, 2) })
show "weld overlay, 1 layer, 2 mm" (liningValidator { clad with Lining = WeldOverlay (2.0, 1) })
show "clad as thick as the wall" (liningValidator { clad with Lining = IntegralClad 45.0 })
show "clad too thick a share" (liningValidator { clad with BaseThickness = 10.0; Lining = IntegralClad 4.0 })
show "inside diameter too small" (liningValidator { clad with MinimumFinishedDiameter = 1995.0 })
show "corrosion eats the clad" (liningValidator { clad with CorrosionAllowance = 3.0 })
