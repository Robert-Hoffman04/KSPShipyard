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
  PartCosts.cfg.example                single parts with their own cost (KSPSHIPYARD_COST; stock parts only)

Settings recap (inside KSPSHIPYARD_SETTINGS):
  MATERIAL   { resource = X   tonnesPerTonne = n }   n tonnes of X per tonne of dry mass (uses X's density)
  MATERIAL   { resource = X   unitsPerTonne = n }    for massless resources
  SUBSTITUTE { resource = Y   payWith = X   factor = f }  contained Y is not taken; each unit costs f units of X

A part's own cost (a KSPSHIPYARD_COST node in any PART, one value per line; see PartCosts.cfg.example):
  replaceDefault = true          leave this part's dry mass out of the MATERIAL cost (default false: on top of it)
  workHours = n                  extra work hours for this part
  area = n / volume = n          its size in m2 / m3, instead of the measured one
  RESOURCE { name = X ... }      any of perTonne (units per t of its dry mass), perVolume (per m3), perArea (per m2)
                                 and perPart; they add up
  PART { name = P  count = n }   ingredient parts, taken from the construction craft's cargo containers (kerbals'
                                 own inventories don't count); count is 1 if left out
Measured sizes are approximate: the area is that of the six sides of the part's drag cube, the volume that of its
colliders (hollow parts count as solid). Parts rescaled with TweakScale scale both; parts that change shape in another
way (procedural parts, variants) use the size of their config, so give those area and volume or use perTonne. Fixed
amounts (perPart, PART, workHours) don't scale. A resource named here is always a construction material.
