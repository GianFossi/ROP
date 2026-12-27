// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of gaskets: classic (flat, spiral wound, jacketed), lenticular, delta, and welded with lips or hollow lips.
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

/// <summary>The type of a gasket, with the dimensions that define its sealing geometry (all in mm).</summary>
type GasketType =
    /// <summary>A classic gasket seated on a flat or raised face: flat, spiral wound, jacketed, corrugated.</summary>
    | Classic
    /// <summary>A lens ring: spherical faces of the given radius touching the flanges on a circle of the given diameter.</summary>
    | Lenticular of sphereRadius: float * contactDiameter: float
    /// <summary>A delta ring (pressure-energised): the width and the height of its section.</summary>
    | Delta of sectionWidth: float * sectionHeight: float
    /// <summary>A welded gasket: two thin lips welded together at the outside diameter; the lip thickness and the lip height.</summary>
    | WeldedLips of lipThickness: float * lipHeight: float
    /// <summary>A welded gasket whose lips are hollow (a rounded, elastic lip); the lip thickness, height and the radius of the hollow.</summary>
    | HollowLips of lipThickness: float * lipHeight: float * hollowRadius: float

/// <summary>A gasket. Lengths in mm.</summary>
type Gasket =
    { /// <summary>Outside diameter.</summary>
      OutsideDiameter: float
      /// <summary>Inside diameter.</summary>
      InsideDiameter: float
      /// <summary>Basic seating width b0 (ASME VIII-1 Table 2-5.2), set by the facing and the gasket; for example half the width for a flat face.</summary>
      BasicSeatingWidth: float
      /// <summary>The type.</summary>
      Type: GasketType }

/// <summary>The width of the gasket, from the inside to the outside diameter.</summary>
/// <param name="gasket">The gasket.</param>
/// <returns>The width N.</returns>
let width (gasket: Gasket) = (gasket.OutsideDiameter - gasket.InsideDiameter) / 2.0

/// <summary>
/// The effective seating width b and the diameter G where the gasket load acts (ASME VIII-1 App. 2, 2-3): b = b0 up to 6.3 mm,
/// else 2.52 sqrt(b0). It is taken that the gasket is in contact over its whole width, so G is the outside diameter less 2b (for a flat face
/// that is the mean diameter of the contact when b0 is up to 6.3 mm, as the code says).
/// </summary>
/// <param name="gasket">The gasket.</param>
/// <returns>The effective width b and the diameter G.</returns>
let effectiveSeating (gasket: Gasket) =
    let b0 = gasket.BasicSeatingWidth
    let b = if b0 <= 6.3 then b0 else 2.52 * sqrt b0
    b, gasket.OutsideDiameter - 2.0 * b

/// <summary>Builds the validator of a gasket.</summary>
/// <returns>A function from a gasket to its validation.</returns>
let gasketValidator =
    createValidatorFor<Gasket>() {
        validate (fun g -> g.OutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun g -> g.InsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun g -> g.BasicSeatingWidth) [ isGreaterThan 0.0 ]
        validate (fun g -> g) [
            withFunction (mustHold "InsideDiameter" "insideLessThanOutside" "The inside diameter must be smaller than the outside diameter" (fun g -> g.InsideDiameter < g.OutsideDiameter))
            // The seating cannot be wider than the gasket itself.
            withFunction (mustHold "BasicSeatingWidth" "seatingFits" "The seating width is larger than the width of the gasket" (fun g -> g.BasicSeatingWidth <= width g))
            withFunction (fun g ->
                match g.Type with
                | Classic -> valid
                | Lenticular (sphere, contact) ->
                    // The contact circle lies between the two diameters, and the sphere is larger than half that circle.
                    mustHold "Type" "lensContact" "The contact diameter must be between the inside and the outside diameter" (fun _ -> contact > g.InsideDiameter && contact < g.OutsideDiameter) g
                    |> Returns.bind (fun () -> mustHold "Type" "lensSphere" "The sphere radius must be larger than half the contact diameter" (fun _ -> sphere > contact / 2.0) g)
                | Delta (w, h) ->
                    mustHold "Type" "deltaSection" "The section must have a width and a height greater than 0, and fit in the width of the gasket" (fun _ -> w > 0.0 && h > 0.0 && w <= width g) g
                | WeldedLips (lip, height) ->
                    // Two lips welded at the outside diameter: each must be thinner than half the height, and the pair fit in the width.
                    mustHold "Type" "lipSection" "The lip thickness and height must be greater than 0, with the lip thinner than half its height" (fun _ -> lip > 0.0 && height > 0.0 && lip < height / 2.0) g
                    |> Returns.bind (fun () -> mustHold "Type" "lipFits" "The lip is longer than the width of the gasket" (fun _ -> height <= width g) g)
                | HollowLips (lip, height, hollow) ->
                    mustHold "Type" "lipSection" "The lip thickness and height must be greater than 0, with the lip thinner than half its height" (fun _ -> lip > 0.0 && height > 0.0 && lip < height / 2.0) g
                    |> Returns.bind (fun () -> mustHold "Type" "hollowRadius" "The hollow must have a radius greater than 0 and fit in the lip height" (fun _ -> hollow > 0.0 && 2.0 * hollow < height) g)
                    |> Returns.bind (fun () -> mustHold "Type" "lipFits" "The lip is longer than the width of the gasket" (fun _ -> height <= width g) g))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A spiral wound gasket, 20 mm wide.</summary>
let spiral = { OutsideDiameter = 400.0; InsideDiameter = 360.0; BasicSeatingWidth = 10.0; Type = Classic }

show "classic gasket" (gasketValidator spiral)
show "lens ring" (gasketValidator { spiral with BasicSeatingWidth = 4.0; Type = Lenticular (250.0, 380.0) })
show "lens ring, contact outside the ring" (gasketValidator { spiral with Type = Lenticular (250.0, 420.0) })
show "delta ring" (gasketValidator { spiral with Type = Delta (14.0, 18.0) })
show "welded lips" (gasketValidator { spiral with Type = WeldedLips (1.0, 12.0) })
show "welded lips too thick" (gasketValidator { spiral with Type = WeldedLips (7.0, 12.0) })
show "hollow lips" (gasketValidator { spiral with Type = HollowLips (1.0, 12.0, 3.0) })
show "hollow lips, hollow too large" (gasketValidator { spiral with Type = HollowLips (1.0, 12.0, 7.0) })
show "seating wider than the gasket" (gasketValidator { spiral with BasicSeatingWidth = 30.0 })
let b, g = effectiveSeating spiral
printfn "Spiral wound gasket: b0 = %.1f mm, b = %.1f mm, G = %.1f mm" spiral.BasicSeatingWidth b g
