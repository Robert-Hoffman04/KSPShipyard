using System.Collections.Generic;
using System.Linq;
using KSPShipyard.Geometry;

namespace KSPShipyard
{
    /// <summary>The construction inputs for a cost estimate (docs/PLAN.md §5): the engineers' levels.</summary>
    public sealed class ConstructionContext
    {
        public List<int> EngineerLevels = new List<int>();

        /// <summary>A kerbal who can build: their profession has one of the BUILDER_SKILLS effects (never its name: mods add
        /// professions, and ExperienceTrait.TypeName is the localised title).</summary>
        public static bool IsEngineer(ProtoCrewMember crew)
        {
            var trait = crew?.experienceTrait;
            if (trait == null) return false;
            return JobRules.HasBuilderSkill(ShipyardConfig.Settings,
                trait.Effects.Where(e => e != null).Select(e => e.Name)
                    .Concat(trait.Config?.Effects?.Where(e => e != null).Select(e => e.Name) ?? Enumerable.Empty<string>()));
        }
    }
}
