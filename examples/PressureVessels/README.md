# Pressure vessel geometry: validation examples

Nineteen runnable scripts that check the **geometry** of the components of a pressure vessel with the validation DSL of Ganfoss.ROP
(`createValidatorFor`, `validate`, `withFunction`). Each one defines the data of a component as a record, builds a validator, and runs it on a
sound case and on several broken ones, printing the outcome:

```text
ASME, 2:1 semi-ellipsoidal                     => valid
ASME, semi-ellipsoidal 1.5:1                   => valid, warnings: Shape [ratio2to1]
ASME, deeper than a hemisphere                 => INVALID: Shape [ellipsoidDepth]
```

```bash
dotnet fsi examples/PressureVessels/06.FormedHeads.fsx
```

## What these examples are, and are not

- They check dimensions: positive, consistent (the diameters nest, the parts fit, the radii close the profile) and, where the design codes
  give one, within the geometric limits of the code (ASME VIII-1, EN 13445-3, TEMA for the heat exchangers).
- They are **not a design calculation**: no thickness, no stress, no load case, and they do not contain the text of the codes.
- **A hard rule is an error; a customary or recommended value is only a warning.** An error means the shape is impossible or outside the
  rules; a warning means "look at this" (a rule of thumb, a recommendation, a case that needs a special analysis).
- Every limit is commented with the clause it comes from, **written from memory of the usual editions**. Check each one against the
  edition you design to before relying on it. Several types of the codes (every sketch of the flat heads, every flange of EN 1591, the
  tubesheets of ASME UHX) are modelled by the data they need and by their consistency, not clause by clause; the missing clause-level
  limits are the place to extend these scripts.
- The dimensions in the sample cases are invented. They are not standard components.
- If the data of the standard components (flanges, gaskets, pipes) must come from a catalogue, take it from the owner of that data and
  validate it with the same validators; do not copy tables into these scripts.

## The scripts

| # | Script | Component | Types modelled |
| --- | --- | --- | --- |
| 1 | `01.CylindersAndPipes.fsx` | Cylinders and pipes | rolled courses with circumferential welds, out-of-roundness, thin-shell limit, pipe wall after mill tolerance |
| 2 | `02.ConicalConcentric.fsx` | Concentric cones | sharp, with knuckle (large end), with flare (small end), intermediate welds; half apex angle (ASME 30 degrees, EN 60 degrees) |
| 3 | `03.ConicalEccentric.fsx` | Eccentric cones | any offset, flat on side, the angle of each side, intermediate welds |
| 4 | `04.ZForging.fsx` | Transition with a welded flat bottom (Z forging) | large cylinder, flat plate with a large opening, small cylinder; corner radii; large-opening limit |
| 5 | `05.FlatHeadsWelded.fsx` | Welded flat heads | integral, butt-welded (with hub), fillet-welded, single groove |
| 6 | `06.FormedHeads.fsx` | Formed heads | hemispherical, semi-ellipsoidal (2:1 and others), torispherical (F and D, 80:10, Klopper, Korbbogen), with and without straight flange |
| 7 | `07.PetalHeads.fsx` | Petal heads | central spherical cap with petals along the edge; thinning of the petals in forming |
| 8 | `08.MainFlanges.fsx` | Main flanges | no hub, straight hub, single and double slope hub; butt weld, slip-on, socket weld; bolting |
| 9 | `09.Gaskets.fsx` | Gaskets | classic, lenticular, delta, welded with lips, welded with hollow lips; effective width b and diameter G |
| 10 | `10.BoltedCovers.fsx` | Main bolted covers | flat and dished; bolting |
| 11 | `11.Tubesheets.fsx` | Tubesheets | fixed, floating head, U-tubes; layouts of 30, 60, 90 and 45 degrees; pitch, ligament, packing |
| 12 | `12.ReinforcementRings.fsx` | Reinforcement rings | ring around a nozzle neck, tell-tale hole, limit of reinforcement (ASME UG-40) |
| 13 | `13.SaddleSupports.fsx` | Saddle supports | two saddles, contact angle, position (Zick), sliding slot |
| 14 | `14.BracketSupports.fsx` | Bracket supports | number, position on the shell, base plate and hole |
| 15 | `15.SkirtSupports.fsx` | Skirt supports | skirt, base ring, anchor bolts, access opening |
| 16 | `16.LiquidLevels.fsx` | Liquid levels inside | vertical and horizontal; alarm levels, nozzles in the vapour, volume of the horizontal shell |
| 17 | `17.InternalLiningClad.fsx` | Internal lining (clad or weld overlay) | integral clad, weld overlay, room left inside |
| 18 | `18.InternalLiningRefractory.fsx` | Internal lining (refractory layers) | layers, temperature through the wall (screening), shell temperature window |
| 19 | `19.ExternalInsulation.fsx` | External insulation | thickness, jacket, support rings, clearance at the nozzles |

`Common.fsx` holds the shared pieces: the design code (`Asme` or `En13445`), the two kinds of rule (`mustHold`, `advise`), and `show`.

## How a script is built

```fsharp
let flatHeadValidator (code: Code) =
    createValidatorFor<FlatHead>() {
        // one property: the DSL reports "ShellDiameter [isGreaterThan]"
        validate (fun h -> h.ShellDiameter) [ isGreaterThan 0.0 ]
        // rules on the whole component: an error (mustHold) or a warning (advise)
        validate (fun h -> h) [
            withFunction (mustHold "Attachment" "weldLegs" "At least one weld leg is needed" (fun h -> ...))
            withFunction (advise "HeadThickness" "thinHead" "The head is thinner than the shell" (fun h -> h.HeadThickness >= h.ShellThickness))
        ]
    }
```

A type that is a choice (a head is hemispherical, ellipsoidal or torispherical) is a discriminated union whose cases carry the dimensions
that type needs: a case cannot be built without them, and the validator matches it exhaustively.

## Where this belongs

These are examples of the validation DSL on a domain, not the engine of a vessel design program. A component model that is going to be used
in a program should live in the repository that owns the vessel model, with the data of the standard components coming from the catalogue
repository; these scripts can be moved there as its first validators.
