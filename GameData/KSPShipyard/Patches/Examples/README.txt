KSPShipyard: example ModuleManager patches for other construction materials
===========================================================================

By default a job costs Ore (1 t of Ore per tonne of the design's dry mass) plus every resource
the design contains; see KSPShipyard.cfg and docs/PLAN.md sections 9.1 and 11.

The files here are examples and are NOT active: ModuleManager only reads files ending in ".cfg".
To use one, rename it from "*.cfg.example" to "*.cfg" (keep only one material example active).
Each is gated with :NEEDS[...], so it does nothing unless the mod that defines the resource is
installed.

  MaterialKits_CRP.cfg.example         CRP MaterialKits instead of Ore (needs Community Resource Pack)
  RocketParts_EL.cfg.example           EL RocketParts instead of Ore (needs Extraplanetary Launchpads)
  KitsAndParts_CRP.cfg.example         two materials: MaterialKits for the structure plus
                                       SpecializedParts (needs Community Resource Pack)
  SolidFuelFromMetal_EL.cfg.example    SolidFuel paid with EL Metal instead of Ore (needs EL)

Settings recap (inside KSPSHIPYARD_SETTINGS):
  MATERIAL   { resource = X   tonnesPerTonne = n }   n tonnes of X per tonne of dry mass (uses X's density)
  MATERIAL   { resource = X   unitsPerTonne = n }    for massless resources
  SUBSTITUTE { resource = Y   payWith = X   factor = f }  contained Y is not taken; each unit costs f units of X
