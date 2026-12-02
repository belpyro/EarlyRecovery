using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace EarlyRecovery
{
    // Kept on every part so staging, docking and quickload cannot silently change a flight's identity.
    public sealed class ModuleRecoveryIdentity : PartModule
    {
        [KSPField(isPersistant = true, guiActiveEditor = true, guiName = "#EarlyRecovery_CriticalPart")]
        [UI_Toggle(enabledText = "#EarlyRecovery_Yes", disabledText = "#EarlyRecovery_No")]
        public bool Critical;
        [KSPField(isPersistant = true)] public bool Initialized;
        [KSPField(isPersistant = true)] public string Design = "";
        [KSPField(isPersistant = true)] public string Flight = "";
        [KSPField(isPersistant = true)] public string Slot = "";
        [KSPField(isPersistant = true)] public string Required = "";
        [KSPField(isPersistant = true)] public string Configuration = "";
        [KSPField(isPersistant = true)] public string FullConfiguration = "";
        [KSPField(isPersistant = true)] public int ConfigurationVersion;
        [KSPField(isPersistant = true)] public bool Flown;
        [KSPField(isPersistant = true)] public bool Assisted;
        [KSPField(isPersistant = true)] public bool DebugFlight;
        [KSPField(isPersistant = true)] public bool GroundChuteCut;
        [KSPField(isPersistant = true)] public bool ChuteCutInFlight;

        public override void OnStart(StartState state)
        {
            base.OnStart(state);
            if (AssemblyManifest.IsLaunchInfrastructure(part.Modules.Cast<PartModule>().Select(m => m.moduleName)))
            {
                Critical = false;
                Initialized = true;
            }
            else if (!Initialized)
            {
                Critical = part.Modules.Cast<PartModule>().Any(m => IsCriticalModule(m.moduleName));
                Initialized = true;
            }
        }
        public static bool IsCriticalModule(string name) => ConfigurationRules.IncludeModule(name, false);
    }

    public static class ConfigurationReader
    {
        public static Tree Read(ConfigNode source)
        {
            var result = new Tree(source.name);
            foreach (ConfigNode.Value value in source.values) result.Add(value.name, value.value);
            foreach (ConfigNode child in source.nodes) result.Children.Add(Read(child));
            return result;
        }
        public static ModuleRecoveryIdentity Tag(Part part) => part.FindModuleImplementing<ModuleRecoveryIdentity>();
        public static string Live(Part part, bool checkAll = false)
        {
            var node = new Tree("LIVE");
            node.Add("part", part.partInfo.name);
            foreach (PartModule module in part.Modules)
            {
                if (module is ModuleRecoveryIdentity) continue;
                if (!ConfigurationRules.IncludeModule(module.moduleName, checkAll)) continue;
                if (ConfigurationRules.IsEngineModule(module.moduleName)) { node.Children.Add(new Tree(module.moduleName)); continue; }
                var type = module.GetType();
                var child = ModuleFields(module.moduleName, type.Assembly.GetName().Name, type.FullName, module.Fields.Cast<BaseField>(), module);
                node.Children.Add(child);
            }
            return Fingerprint.Hash(Fingerprint.Canonical(node));
        }
        public static Tree ModuleFields(string moduleName, string assembly, string type, IEnumerable<BaseField> fields, object host)
        {
            var node = new Tree(moduleName);
            var captured = new HashSet<string>(StringComparer.Ordinal);
            foreach (BaseField field in fields)
            {
                if (!field.isPersistant) continue;
                // Read fresh declaration metadata: BaseField and its Attribute both hold mutable PAW visibility.
                var declaration = field.MemberInfo == null ? null :
                    Attribute.GetCustomAttribute(field.MemberInfo, typeof(KSPField)) as KSPField;
                if (declaration == null) throw new InvalidOperationException("Cannot read KSPField declaration: " + moduleName + "." + field.name);
                if (!declaration.isPersistant || !ConfigurationRules.IncludeLiveField(moduleName, field.name,
                    declaration.guiActiveEditor, assembly, type)) continue;
                object value = field.GetValue(host);
                node.Add(field.name, value is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : value?.ToString() ?? "");
                captured.Add(field.name);
            }
            if (ConfigurationRules.RequiredFields(assembly, type).Any(name => !captured.Contains(name)))
                throw new InvalidOperationException("Cannot read required configuration fields: " + moduleName);
            return node;
        }
    }
}
