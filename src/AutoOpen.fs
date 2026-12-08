// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Opens the namespace ROP.Extensions automatically in every project that references the library, so that
//           the Option, Choice and Result additions appear next to the FSharp.Core functions without any `open`.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Only ROP.Extensions is opened, no longer the whole of ROP.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

namespace ROP.Extensions

/// <summary>Holder of the assembly attribute; it has no members.</summary>
module internal AssemblyAutoOpen =

    // The compiler of a consuming project reads this attribute and opens the namespace after FSharp.Core,
    // so the modules of both are merged. Do not add here a name FSharp.Core already has: it would be hidden.
    [<assembly: AutoOpen("ROP.Extensions")>]
    do ()
