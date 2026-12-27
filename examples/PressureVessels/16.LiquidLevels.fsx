// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of the liquid levels inside a vessel, vertical or horizontal: order, margins, and the volume held.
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

/// <summary>The orientation of the vessel.</summary>
type Orientation =
    /// <summary>A vertical vessel: levels are measured from the bottom tangent line, up to the top tangent line.</summary>
    | Vertical
    /// <summary>A horizontal vessel: levels are measured from the bottom of the shell, up to its top (the inside diameter).</summary>
    | Horizontal

/// <summary>The levels of a vessel. Lengths in mm.</summary>
type LevelSet =
    { /// <summary>The orientation.</summary>
      Orientation: Orientation
      /// <summary>Inside diameter.</summary>
      InsideDiameter: float
      /// <summary>Tangent-to-tangent length (the height of a vertical vessel).</summary>
      TangentLength: float
      /// <summary>Lowest liquid level: low-low alarm or trip.</summary>
      LowLow: float
      /// <summary>Low level alarm.</summary>
      Low: float
      /// <summary>Normal operating level.</summary>
      Normal: float
      /// <summary>High level alarm.</summary>
      High: float
      /// <summary>High-high alarm or trip.</summary>
      HighHigh: float
      /// <summary>Elevation of the lowest nozzle that must stay in the vapour (an inlet or an outlet to the vapour space), same datum as the levels.</summary>
      LowestVapourNozzle: float }

/// <summary>The most the liquid can reach: the height of a vertical vessel, the diameter of a horizontal one.</summary>
/// <param name="levels">The levels.</param>
/// <returns>The full level.</returns>
let fullLevel (levels: LevelSet) =
    match levels.Orientation with
    | Vertical -> levels.TangentLength
    | Horizontal -> levels.InsideDiameter

/// <summary>The volume of liquid in the cylindrical part of a horizontal vessel at a given level (the heads are not included).</summary>
/// <param name="levels">The levels (diameter and length are used).</param>
/// <param name="level">The level measured from the bottom of the shell.</param>
/// <returns>The volume in cubic millimetres; the area of the circular segment times the length.</returns>
let horizontalVolume (levels: LevelSet) (level: float) =
    let r = levels.InsideDiameter / 2.0
    let h = max 0.0 (min level levels.InsideDiameter)
    let segment = r * r * Math.Acos ((r - h) / r) - (r - h) * sqrt (max 0.0 (2.0 * r * h - h * h))
    segment * levels.TangentLength

/// <summary>The validator of a set of levels.</summary>
let levelValidator =
    createValidatorFor<LevelSet>() {
        validate (fun l -> l.InsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun l -> l.TangentLength) [ isGreaterThan 0.0 ]
        validate (fun l -> l.LowLow) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun l -> l) [
            // The alarm levels must be in order, strictly: two alarms at the same level are not two alarms.
            withFunction (mustHold "Normal" "levelOrder" "The levels must grow from low-low to high-high" (fun l -> l.LowLow < l.Low && l.Low < l.Normal && l.Normal < l.High && l.High < l.HighHigh))
            withFunction (mustHold "HighHigh" "belowFull" "The high-high level must be below the full level of the vessel" (fun l -> l.HighHigh < fullLevel l))
            // A nozzle that must stay in the vapour must be above the highest level.
            withFunction (mustHold "LowestVapourNozzle" "nozzleAboveLevel" "A vapour nozzle is below the high-high level" (fun l -> l.LowestVapourNozzle > l.HighHigh))
            // Customary checks: a gap between the alarms that the instrument and the operator can use, and a vapour space in a horizontal vessel.
            withFunction (advise "Low" "alarmGap" "Less than 50 mm between two consecutive alarm levels" (fun l -> [ l.LowLow; l.Low; l.Normal; l.High; l.HighHigh ] |> List.pairwise |> List.forall (fun (a, b) -> b - a >= 50.0)))
            withFunction (fun l ->
                match l.Orientation with
                | Horizontal -> advise "HighHigh" "vapourSpace" "Less than 20 % of the diameter left for the vapour (rule of thumb for the disengagement)" (fun l -> l.HighHigh <= 0.8 * l.InsideDiameter) l
                | Vertical -> valid)
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A horizontal separator, 2 m by 6 m.</summary>
let horizontal =
    { Orientation = Horizontal; InsideDiameter = 2000.0; TangentLength = 6000.0; LowLow = 200.0; Low = 300.0; Normal = 800.0; High = 1200.0; HighHigh = 1400.0; LowestVapourNozzle = 2000.0 }
/// <summary>A vertical vessel, 1.8 m by 5 m.</summary>
let vertical = { horizontal with Orientation = Vertical; InsideDiameter = 1800.0; TangentLength = 5000.0; LowestVapourNozzle = 4600.0; HighHigh = 3500.0; High = 3000.0; Normal = 2000.0; Low = 800.0; LowLow = 400.0 }

show "horizontal" (levelValidator horizontal)
show "vertical" (levelValidator vertical)
show "levels out of order" (levelValidator { horizontal with Low = 900.0 })
show "high-high above the diameter" (levelValidator { horizontal with HighHigh = 2100.0 })
show "vapour nozzle below the high-high" (levelValidator { vertical with LowestVapourNozzle = 3200.0 })
show "alarms 10 mm apart" (levelValidator { horizontal with High = 1390.0 })
show "horizontal, almost full" (levelValidator { horizontal with HighHigh = 1700.0; LowestVapourNozzle = 2000.0 })
printfn "Liquid in the shell at the normal level: %.2f m3" (horizontalVolume horizontal horizontal.Normal / 1e9)
