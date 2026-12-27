// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of cylindrical shells (rolled courses with circumferential welds) and of pipes.
//
// REVISIONS:
//
// 27/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

#load "Common.fsx"

open ROP
open ROP.Validation
open PressureVessels.Common

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A cylindrical shell made of rolled courses. Lengths and diameters in mm.</summary>
type Cylinder =
    { /// <summary>Inside diameter, corroded condition.</summary>
      InsideDiameter: float
      /// <summary>Thickness, corroded condition.</summary>
      Thickness: float
      /// <summary>Tangent-to-tangent length.</summary>
      Length: float
      /// <summary>Length of every course; the circumferential welds are between them. One course means no intermediate weld.</summary>
      Courses: float list
      /// <summary>Largest minus smallest inside diameter, as a percentage of the nominal one (out-of-roundness).</summary>
      OutOfRoundnessPercent: float }

/// <summary>A pipe used as a shell. Lengths in mm.</summary>
type Pipe =
    { /// <summary>Outside diameter.</summary>
      OutsideDiameter: float
      /// <summary>Nominal wall thickness.</summary>
      NominalWall: float
      /// <summary>Mill under-tolerance as a percentage of the nominal wall (12.5 for the usual seamless pipe).</summary>
      MillToleranceUnderPercent: float
      /// <summary>Corrosion allowance.</summary>
      CorrosionAllowance: float
      /// <summary>Thickness required by the design calculation (not computed here).</summary>
      RequiredThickness: float }

/// <summary>The out-of-roundness limit of a code, in percent: ASME VIII-1 UG-80(a) 1 %; EN 13445-4 (fabrication) 1.5 %, to be checked.</summary>
/// <param name="code">The design code.</param>
/// <returns>The limit.</returns>
let maxOutOfRoundness (code: Code) = match code with Asme -> 1.0 | En13445 -> 1.5

/// <summary>Builds the validator of a cylinder for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a cylinder to its validation.</returns>
let cylinderValidator (code: Code) =
    createValidatorFor<Cylinder>() {
        validate (fun c -> c.InsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Thickness) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Length) [ isGreaterThan 0.0 ]
        // Every course must have a positive length.
        validate (fun c -> c.Courses) [ isNotEmpty; eachItemWith (fun length -> if length > 0.0 then valid else Returns.fail (item "Length" "isGreaterThan" "Must be greater than 0")) ]
        validate (fun c -> c) [
            // The courses make up the whole length (1 mm tolerance for the rounding of the drawing).
            withFunction (mustHold "Courses" "coursesSum" "The courses must add up to the length" (fun c -> abs (List.sum c.Courses - c.Length) <= 1.0))
            // A wall thicker than the radius is not a shell.
            withFunction (mustHold "Thickness" "thicknessBelowRadius" "The thickness must be less than the inside radius" (fun c -> c.Thickness < c.InsideDiameter / 2.0))
            // Thin-shell formulas: ASME UG-27(c)(1) t <= R/2; EN 13445-3 7.4 outside/inside diameter ratio <= 1.2.
            withFunction (advise "Thickness" "thinShellLimit" (sprintf "Outside the limit of the thin-shell formulas of %s" (codeName code))
                            (fun c ->
                                match code with
                                | Asme -> c.Thickness <= c.InsideDiameter / 4.0
                                | En13445 -> (c.InsideDiameter + 2.0 * c.Thickness) / c.InsideDiameter <= 1.2))
            withFunction (advise "OutOfRoundnessPercent" "outOfRoundness" (sprintf "Out-of-roundness above %.1f %%" (maxOutOfRoundness code)) (fun c -> c.OutOfRoundnessPercent <= maxOutOfRoundness code))
        ]
    }

/// <summary>The validator of a pipe: after the mill tolerance and the corrosion the wall must still reach the required thickness.</summary>
let pipeValidator =
    createValidatorFor<Pipe>() {
        validate (fun p -> p.OutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun p -> p.NominalWall) [ isGreaterThan 0.0 ]
        validate (fun p -> p.CorrosionAllowance) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun p -> p.MillToleranceUnderPercent) [ isGreaterThanOrEqualTo 0.0; isLessThan 100.0 ]
        validate (fun p -> p) [
            withFunction (mustHold "NominalWall" "wallBelowRadius" "The wall must be less than the outside radius" (fun p -> p.NominalWall < p.OutsideDiameter / 2.0))
            withFunction (mustHold "NominalWall" "wallNotEnough" "Nominal wall less mill tolerance less corrosion is below the required thickness"
                            (fun p -> p.NominalWall * (1.0 - p.MillToleranceUnderPercent / 100.0) - p.CorrosionAllowance >= p.RequiredThickness))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A sound cylinder of three courses.</summary>
let good = { InsideDiameter = 2000.0; Thickness = 20.0; Length = 6000.0; Courses = [ 2000.0; 2000.0; 2000.0 ]; OutOfRoundnessPercent = 0.4 }

show "ASME, sound cylinder" (cylinderValidator Asme good)
show "ASME, courses do not add up" (cylinderValidator Asme { good with Courses = [ 2000.0; 2000.0; 1500.0 ] })
show "ASME, thick wall (t > R/2)" (cylinderValidator Asme { good with Thickness = 600.0 })
show "ASME, out of round 1.2 %" (cylinderValidator Asme { good with OutOfRoundnessPercent = 1.2 })
show "EN 13445, out of round 1.2 % (within 1.5)" (cylinderValidator En13445 { good with OutOfRoundnessPercent = 1.2 })
show "EN 13445, zero-length course" (cylinderValidator En13445 { good with Courses = [ 3000.0; 0.0; 3000.0 ] })

/// <summary>A 12-inch pipe, wall 12.7 mm.</summary>
let pipe = { OutsideDiameter = 323.9; NominalWall = 12.7; MillToleranceUnderPercent = 12.5; CorrosionAllowance = 3.0; RequiredThickness = 7.5 }

show "pipe, enough wall" (pipeValidator pipe)
show "pipe, wall used up by tolerance" (pipeValidator { pipe with RequiredThickness = 9.0 })
