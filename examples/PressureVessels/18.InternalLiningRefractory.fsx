// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry and temperature screening of internal refractory linings: layers, room inside the shell, and the temperatures through the wall.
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

/// <summary>One layer of a refractory lining, from the hot face outwards. Lengths in mm.</summary>
type Layer =
    { /// <summary>The name of the material.</summary>
      Material: string
      /// <summary>Thickness of the layer.</summary>
      Thickness: float
      /// <summary>Thermal conductivity, in W/(m K), at the working temperature.</summary>
      Conductivity: float
      /// <summary>The highest temperature the material is rated for, in degrees C.</summary>
      MaximumServiceTemperature: float }

/// <summary>A refractory-lined shell. Lengths in mm, temperatures in degrees C.</summary>
type RefractoryLining =
    { /// <summary>Inside diameter of the steel shell.</summary>
      ShellInsideDiameter: float
      /// <summary>Smallest inside diameter the process needs after the lining.</summary>
      MinimumFinishedDiameter: float
      /// <summary>The layers, hot face first.</summary>
      Layers: Layer list
      /// <summary>Temperature of the gas at the hot face.</summary>
      GasTemperature: float
      /// <summary>Temperature of the air outside.</summary>
      AmbientTemperature: float
      /// <summary>Heat transfer coefficient from the outside of the shell to the air, in W/(m2 K) (about 10 to 15 for still air).</summary>
      OutsideCoefficient: float
      /// <summary>The highest temperature the shell may reach (design metal temperature, or the limit for the acid dew point).</summary>
      MaximumShellTemperature: float
      /// <summary>The lowest temperature the shell must keep (above the dew point of the gas, to avoid condensation).</summary>
      MinimumShellTemperature: float }

/// <summary>The temperature at the outer face of each layer and of the shell, in a steady state through a flat wall (the lining is thin
/// against the radius; the correction for the curvature is neglected). The first value is the hot face, the last is the shell.</summary>
/// <param name="lining">The lining.</param>
/// <returns>The temperatures from the hot face to the shell.</returns>
let temperatures (lining: RefractoryLining) =
    // Thermal resistances in m2 K / W: each layer, then the air film outside.
    let resistances = lining.Layers |> List.map (fun l -> l.Thickness / 1000.0 / l.Conductivity)
    let total = List.sum resistances + 1.0 / lining.OutsideCoefficient
    let flux = (lining.GasTemperature - lining.AmbientTemperature) / total
    // From the hot face, subtracting the drop of each layer.
    List.scan (fun t r -> t - flux * r) lining.GasTemperature resistances

/// <summary>The validator of a refractory lining.</summary>
let refractoryValidator =
    createValidatorFor<RefractoryLining>() {
        validate (fun r -> r.ShellInsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun r -> r.OutsideCoefficient) [ isGreaterThan 0.0 ]
        validate (fun r -> r.Layers) [ isNotEmpty
                                       eachItemWith (fun l ->
                                            if l.Thickness > 0.0 && l.Conductivity > 0.0 then valid
                                            else Returns.fail (item "Layer" "layerPositive" "Thickness and conductivity must be greater than 0")) ]
        validate (fun r -> r) [
            withFunction (mustHold "GasTemperature" "gasHotterThanAmbient" "The gas must be hotter than the air outside" (fun r -> r.GasTemperature > r.AmbientTemperature))
            withFunction (mustHold "MinimumShellTemperature" "temperatureWindow" "The minimum shell temperature must be below the maximum" (fun r -> r.MinimumShellTemperature < r.MaximumShellTemperature))
            // The lining takes room: the diameter left must be what the process needs.
            withFunction (mustHold "Layers" "finishedDiameter" "The lining leaves less than the minimum inside diameter"
                            (fun r -> r.ShellInsideDiameter - 2.0 * (r.Layers |> List.sumBy (fun l -> l.Thickness)) >= r.MinimumFinishedDiameter))
            // Every layer must stand the temperature at its hot face: the gas for the first, the face of the previous layer for the others.
            withFunction (fun r ->
                if r.Layers |> List.exists (fun l -> l.Thickness <= 0.0 || l.Conductivity <= 0.0) || r.GasTemperature <= r.AmbientTemperature then valid
                else
                    List.zip r.Layers (temperatures r |> List.take r.Layers.Length)
                    |> List.fold (fun acc (layer, hotFace) ->
                        acc |> Returns.bind (fun () ->
                            mustHold "Layers" "serviceTemperature" (sprintf "%s sees %.0f C at its hot face, above its limit of %.0f C" layer.Material hotFace layer.MaximumServiceTemperature)
                                (fun _ -> hotFace <= layer.MaximumServiceTemperature) r)) valid)
            // The shell temperature must stay within the window of the design: not above the design temperature, not below the dew point.
            withFunction (fun r ->
                if r.Layers |> List.exists (fun l -> l.Thickness <= 0.0 || l.Conductivity <= 0.0) || r.GasTemperature <= r.AmbientTemperature then valid
                else
                    let shell = List.last (temperatures r)
                    mustHold "MaximumShellTemperature" "shellTooHot" (sprintf "The shell reaches %.0f C, above its limit of %.0f C" shell r.MaximumShellTemperature) (fun _ -> shell <= r.MaximumShellTemperature) r
                    |> Returns.bind (fun () -> mustHold "MinimumShellTemperature" "shellTooCold" (sprintf "The shell is at %.0f C, below its minimum of %.0f C: condensation" shell r.MinimumShellTemperature) (fun _ -> shell >= r.MinimumShellTemperature) r))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A dense castable on an insulating castable, in a steel shell, with a gas at 900 C.</summary>
let good =
    { ShellInsideDiameter = 3000.0; MinimumFinishedDiameter = 2500.0
      Layers =
        [ { Material = "Dense castable"; Thickness = 100.0; Conductivity = 1.5; MaximumServiceTemperature = 1400.0 }
          { Material = "Insulating castable"; Thickness = 100.0; Conductivity = 0.35; MaximumServiceTemperature = 1000.0 } ]
      GasTemperature = 900.0; AmbientTemperature = 20.0; OutsideCoefficient = 12.0; MaximumShellTemperature = 250.0; MinimumShellTemperature = 120.0 }

show "two layers, gas at 900 C" (refractoryValidator good)
show "gas at 1300 C: the insulation burns" (refractoryValidator { good with GasTemperature = 1300.0 })
show "thin lining: the shell is hot" (refractoryValidator { good with Layers = [ { Material = "Dense castable"; Thickness = 50.0; Conductivity = 1.5; MaximumServiceTemperature = 1400.0 } ] })
show "thick lining: the shell is cold" (refractoryValidator { good with GasTemperature = 400.0; Layers = good.Layers @ [ { Material = "Ceramic fibre"; Thickness = 100.0; Conductivity = 0.15; MaximumServiceTemperature = 800.0 } ] })
show "lining takes the whole bore" (refractoryValidator { good with MinimumFinishedDiameter = 2900.0 })
show "a layer of zero thickness" (refractoryValidator { good with Layers = [ { Material = "Nothing"; Thickness = 0.0; Conductivity = 1.0; MaximumServiceTemperature = 1000.0 } ] })
printfn "Temperatures hot face to shell: %s C" (temperatures good |> List.map (sprintf "%.0f") |> String.concat ", ")
