// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of welded flat heads: the attachment types and the data each one needs.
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

/// <summary>How a flat head is attached to the shell. Each case carries the dimensions its geometry needs.</summary>
type Attachment =
    /// <summary>Flat head and shell forged or machined in one piece, with an inside corner radius (ASME UG-34 sketches a, b, c; EN 13445-3 clause 10).</summary>
    | Integral of cornerRadius: float
    /// <summary>Plate welded to the end of the shell with a full-penetration butt weld, possibly with a machined hub (UG-34 sketches e, f, g).</summary>
    | ButtWelded of hubLength: float
    /// <summary>Plate set inside the shell and fillet-welded on the outside and/or the inside (UG-34 sketches b-1, b-2, d).</summary>
    | FilletWelded of outsideLeg: float * insideLeg: float
    /// <summary>Plate welded on the shell end with a single full-penetration groove weld from one side (UG-34 sketch i).</summary>
    | SingleGroove of throat: float

/// <summary>A circular flat head welded to a cylindrical shell. Lengths in mm.</summary>
type FlatHead =
    { /// <summary>Inside diameter of the shell.</summary>
      ShellDiameter: float
      /// <summary>Thickness of the shell, corroded condition.</summary>
      ShellThickness: float
      /// <summary>Thickness of the flat head, corroded condition.</summary>
      HeadThickness: float
      /// <summary>How it is attached.</summary>
      Attachment: Attachment }

/// <summary>Builds the validator of a flat head for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a flat head to its validation.</returns>
let flatHeadValidator (code: Code) =
    createValidatorFor<FlatHead>() {
        validate (fun h -> h.ShellDiameter) [ isGreaterThan 0.0 ]
        validate (fun h -> h.ShellThickness) [ isGreaterThan 0.0 ]
        validate (fun h -> h.HeadThickness) [ isGreaterThan 0.0 ]
        validate (fun h -> h) [
            // The dimensions of the attachment must be there and be positive: a type is only well defined with all its data.
            withFunction (fun h ->
                match h.Attachment with
                | Integral r -> mustHold "Attachment" "cornerRadius" "The inside corner radius must be greater than 0" (fun _ -> r > 0.0) h
                | ButtWelded hub -> mustHold "Attachment" "hubLength" "The hub length cannot be negative" (fun _ -> hub >= 0.0) h
                | FilletWelded (outside, inside) -> mustHold "Attachment" "weldLegs" "The weld legs cannot be negative, and at least one must be present" (fun _ -> outside >= 0.0 && inside >= 0.0 && outside + inside > 0.0) h
                | SingleGroove throat -> mustHold "Attachment" "throat" "The groove weld throat must be greater than 0" (fun _ -> throat > 0.0) h)
            // A fillet weld smaller than the thinner of the two parts is not credited as full strength (customary check; the codes give the
            // minimum leg sizes sketch by sketch, ASME UG-34 Fig. 34 and EN 13445-3 10.4).
            withFunction (advise "Attachment" "weldSize" "Fillet legs add up to less than the shell thickness: check the minimum sizes of the sketch"
                            (fun h ->
                                match h.Attachment with
                                | FilletWelded (outside, inside) -> outside + inside >= h.ShellThickness
                                | _ -> true))
            // A flat head is normally thicker than its shell; the other way round deserves a look.
            withFunction (advise "HeadThickness" "thinHead" "The flat head is thinner than the shell" (fun h -> h.HeadThickness >= h.ShellThickness))
            // A very slender flat head deflects more than the formulas of the code assume. The limit of 100 is a rule of thumb, not a
            // value read from the code: replace it with the applicability limit of the formula you use.
            withFunction (advise "HeadThickness" "slenderness" (sprintf "Diameter above 100 thicknesses (rule of thumb): confirm that the %s formula still applies" (codeName code))
                            (fun h -> h.ShellDiameter / h.HeadThickness <= 100.0))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A sound head.</summary>
let good = { ShellDiameter = 1500.0; ShellThickness = 16.0; HeadThickness = 60.0; Attachment = ButtWelded 50.0 }

show "ASME, butt welded with a hub" (flatHeadValidator Asme good)
show "ASME, integral, radius 20" (flatHeadValidator Asme { good with Attachment = Integral 20.0 })
show "ASME, integral, no radius" (flatHeadValidator Asme { good with Attachment = Integral 0.0 })
show "EN 13445, fillet welded, small legs" (flatHeadValidator En13445 { good with Attachment = FilletWelded (6.0, 4.0) })
show "EN 13445, fillet welded, no weld" (flatHeadValidator En13445 { good with Attachment = FilletWelded (0.0, 0.0) })
show "single groove, throat 12" (flatHeadValidator Asme { good with Attachment = SingleGroove 12.0 })
show "head thinner than the shell" (flatHeadValidator Asme { good with HeadThickness = 10.0 })
