using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using MelonLoader;

namespace RevolutionIdleHelper
{
    /// <summary>
    /// Finds and calls the game's own methods by reflection, so the mod does not hard-depend on
    /// exact class names. Every lookup can be overridden from MelonPreferences
    /// ("TypeName.MemberName") if the automatic search picks the wrong thing.
    /// </summary>
    internal static class GameBridge
    {
        private const BindingFlags All =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        private static readonly string[] GameAssemblyNames = { "Assembly-CSharp", "Assembly-CSharp-firstpass" };
        private static readonly string[] SingletonNames = { "Instance", "instance", "_instance", "I", "Inst", "inst", "Singleton", "singleton", "Main", "main", "Current", "current" };

        private static List<Type> _types;

        public static MelonLogger.Instance Log;

        public static List<Type> GameTypes
        {
            get
            {
                if (_types != null && _types.Count > 0) return _types;
                _types = new List<Type>();
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var name = asm.GetName().Name;
                    if (!GameAssemblyNames.Contains(name)) continue;
                    Type[] types;
                    try { types = asm.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                    _types.AddRange(types.Where(t => !t.Name.Contains("<") && !t.Name.StartsWith("__")));
                }
                return _types;
            }
        }

        // ------------------------------------------------------------------ method lookup

        /// <summary>A rule for picking a method when no exact name is configured.</summary>
        public sealed class Search
        {
            public string[] ExactNames = new string[0];     // tried first, in order
            public string[] MustContainAll = new string[0]; // all required (method name or type name)
            public string[] MustContainAny = new string[0]; // at least one required in the method name
            public string[] Prefer = new string[0];         // bonus score when present in the method name
            public string[] TypeHints = new string[0];      // bonus score when present in the type name
            public bool SkipUiTypes;                        // ignore methods on UI/Text/Panel classes
        }

        private static readonly string[] BadPrefixes = { "get_", "set_", "add_", "remove_", "Can", "Is", "Has", "Get", "Update", "Refresh", "Show", "Hide", "Display", "Draw", "Calc", "Calculate", "Check", "Should", "Set", "Load", "Save", "Format", "Animate", "Play" };

        public static MethodInfo FindMethod(string overrideSpec, Search s, out string description)
        {
            description = null;

            if (!string.IsNullOrEmpty(overrideSpec))
            {
                var m = ResolveSpecMethod(overrideSpec);
                if (m != null) { description = Describe(m); return m; }
                Log.Warning($"Configured method '{overrideSpec}' was not found, falling back to automatic search.");
            }

            var methods = GameTypes.SelectMany(SafeMethods).Where(m => !m.IsAbstract && !m.ContainsGenericParameters).ToList();

            foreach (var exact in s.ExactNames)
            {
                var hit = methods
                    .Where(m => m.Name.Equals(exact, StringComparison.OrdinalIgnoreCase) && Contains(m.Name, s.MustContainAll))
                    .Where(m => !IsBlockedType(m.DeclaringType) && CanFillArguments(m))
                    .OrderBy(m => m.GetParameters().Count(p => !p.IsOptional))
                    .ThenByDescending(m => Score(m, s))
                    .FirstOrDefault();
                if (hit != null) { description = Describe(hit); return hit; }
            }

            var best = methods
                .Where(m => !BadPrefixes.Any(p => m.Name.StartsWith(p, StringComparison.Ordinal)))
                .Where(m => Contains(m.Name, s.MustContainAll)) // e.g. "Infinity" must be in the method's own name
                .Where(m => !IsBlockedType(m.DeclaringType) && !IsBlockedName(m.Name) && CanFillArguments(m))
                .Where(m => !s.SkipUiTypes || !UiTypeWords.Any(w => m.DeclaringType.Name.IndexOf(w, StringComparison.Ordinal) >= 0))
                .Where(m => s.MustContainAny.Length == 0 || s.MustContainAny.Any(k => m.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                .Where(m => m.GetParameters().Count(p => !p.IsOptional) <= 2)
                .OrderByDescending(m => Score(m, s))
                .FirstOrDefault();
            if (best != null) description = Describe(best) + " (auto-detected)";
            return best;
        }

        private static int Score(MethodInfo m, Search s)
        {
            int score = 0;
            foreach (var p in s.Prefer) if (m.Name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0) score += 10;
            foreach (var h in s.TypeHints) if (m.DeclaringType.Name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0) score += 5;
            score -= m.GetParameters().Count(p => !p.IsOptional) * 3;
            score -= m.Name.Length / 8; // prefer short, direct names
            return score;
        }

        private static bool Contains(string haystack, string[] needles) =>
            needles.All(n => haystack.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);

        private static IEnumerable<MethodInfo> SafeMethods(Type t)
        {
            try { return t.GetMethods(All); } catch { return Enumerable.Empty<MethodInfo>(); }
        }

        private static Type FindType(string name)
        {
            return GameTypes.FirstOrDefault(t => t.FullName == name || t.Name == name
                                                 || t.FullName == "Il2Cpp." + name || (t.FullName ?? "").EndsWith("." + name));
        }

        private static MethodInfo ResolveSpecMethod(string spec)
        {
            int dot = spec.LastIndexOf('.');
            if (dot <= 0) return null;
            var type = FindType(spec.Substring(0, dot));
            var name = spec.Substring(dot + 1);
            return type?.GetMethods(All).Where(m => m.Name == name).OrderBy(m => m.GetParameters().Length).FirstOrDefault();
        }

        public static string Describe(MemberInfo m) =>
            $"{m.DeclaringType.FullName}.{m.Name}" + (m is MethodInfo mi ? "(" + string.Join(", ", mi.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")" : "");

        // ------------------------------------------------------------------ invocation

        /// <summary>
        /// True if every required parameter can be given a real value (numbers, bools, strings, enums, big-number types).
        /// Methods that need game objects (a zodiac, a list of ids...) are never called with null: in an IL2CPP game
        /// that can crash the game or corrupt the save.
        /// </summary>
        public static bool CanFillArguments(MethodInfo m)
        {
            foreach (var p in m.GetParameters())
            {
                if (p.IsOptional) continue;
                var t = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                if (t == typeof(bool) || t == typeof(string) || t.IsEnum || Primitives.Contains(t)) continue;
                if (NumericConversions(t) != null) continue;
                try
                {
                    if (t.GetConstructor(new[] { typeof(double) }) != null) continue;
                    if (t.GetMethods(BindingFlags.Public | BindingFlags.Static).Any(x => x.Name == "op_Implicit" && x.ReturnType == t
                            && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(double))) continue;
                }
                catch { }
                return false;
            }
            return true;
        }

        /// <summary>Calls a method, finding an object to call it on and filling its parameters.</summary>
        public static object Invoke(MethodInfo m, double amount)
        {
            object target = null;
            if (!m.IsStatic)
            {
                target = FindInstance(m.DeclaringType);
                if (target == null)
                    throw new InvalidOperationException($"No live instance of {m.DeclaringType.FullName} found (is a save loaded?).");
            }
            if (!CanFillArguments(m))
                throw new InvalidOperationException($"{m.DeclaringType.Name}.{m.Name} needs game objects as arguments " +
                    $"({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))}); not calling it with empty values.");
            var args = m.GetParameters().Select(p => MakeArg(p, amount)).ToArray();
            return m.Invoke(target, args);
        }

        private static object MakeArg(ParameterInfo p, double amount)
        {
            if (p.IsOptional && p.DefaultValue != DBNull.Value && p.DefaultValue != Missing.Value) return p.DefaultValue;
            var t = p.ParameterType;
            if (t.IsByRef) t = t.GetElementType();
            return MakeArg(t, amount);
        }

        private static object MakeArg(Type t, double amount)
        {
            if (t == typeof(bool)) return true; // "force"/"skipChecks" style flags
            if (t == typeof(string)) return "";
            if (t == typeof(double)) return amount;
            if (t == typeof(float)) return (float)amount;
            if (t == typeof(decimal)) return (decimal)amount;
            if (t == typeof(long)) return (long)amount;
            if (t == typeof(ulong)) return (ulong)amount;
            if (t == typeof(int)) return (int)Math.Min(amount, int.MaxValue);
            if (t == typeof(uint)) return (uint)Math.Min(amount, uint.MaxValue);

            // Big-number types (BigDouble, etc.): try implicit conversion or a numeric constructor.
            var conv = t.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(x => (x.Name == "op_Implicit" || x.Name == "op_Explicit") && x.ReturnType == t
                                     && x.GetParameters().Length == 1 && x.GetParameters()[0].ParameterType == typeof(double));
            if (conv != null) return conv.Invoke(null, new object[] { amount });
            var ctor = t.GetConstructor(new[] { typeof(double) });
            if (ctor != null) return ctor.Invoke(new object[] { amount });

            if (t.IsEnum) return Enum.GetValues(t).GetValue(0);
            return t.IsValueType ? Activator.CreateInstance(t) : null;
        }

        /// <summary>Finds a live object of the given type: static singleton, then scene object, then any static reference.</summary>
        public static object FindInstance(Type type)
        {
            // 1. Singleton on the type itself (or its base types)
            for (var t = type; t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (var n in SingletonNames)
                {
                    var v = ReadStatic(t, n, type);
                    if (v != null) return v;
                }
            }

            // 2. Any static field/property on the type that holds an instance of it
            foreach (var v in StaticValuesOfType(type, type)) return v;

            // 3. Scene object
            if (typeof(UnityEngine.Object).IsAssignableFrom(type))
            {
                var o = FindUnityObject(type);
                if (o != null) return o;
            }

            // 4. Static reference held anywhere in the game, or one level down inside a singleton
            foreach (var t in GameTypes)
                foreach (var v in StaticValuesOfType(t, type)) return v;
            foreach (var t in GameTypes)
            {
                foreach (var n in SingletonNames)
                {
                    var holder = ReadStatic(t, n, t);
                    if (holder == null) continue;
                    var inner = InstanceValueOfType(holder, type);
                    if (inner != null) return inner;
                }
            }
            return null;
        }

        private static object ReadStatic(Type t, string name, Type wanted)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            try
            {
                var p = t.GetProperty(name, f);
                if (p != null && p.GetIndexParameters().Length == 0 && wanted.IsAssignableFrom(p.PropertyType))
                {
                    var v = p.GetValue(null, null);
                    if (IsAlive(v)) return v;
                }
                var fi = t.GetField(name, f);
                if (fi != null && wanted.IsAssignableFrom(fi.FieldType))
                {
                    var v = fi.GetValue(null);
                    if (IsAlive(v)) return v;
                }
            }
            catch { }
            return null;
        }

        private static IEnumerable<object> StaticValuesOfType(Type holder, Type wanted)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
            var found = new List<object>();
            try
            {
                foreach (var p in holder.GetProperties(f))
                {
                    if (p.GetIndexParameters().Length != 0 || !wanted.IsAssignableFrom(p.PropertyType)) continue;
                    try { var v = p.GetValue(null, null); if (IsAlive(v)) found.Add(v); } catch { }
                }
                foreach (var fi in holder.GetFields(f))
                {
                    if (!wanted.IsAssignableFrom(fi.FieldType)) continue;
                    try { var v = fi.GetValue(null); if (IsAlive(v)) found.Add(v); } catch { }
                }
            }
            catch { }
            return found;
        }

        private static object InstanceValueOfType(object holder, Type wanted)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var t = holder.GetType();
            try
            {
                foreach (var p in t.GetProperties(f))
                {
                    if (p.GetIndexParameters().Length != 0 || !wanted.IsAssignableFrom(p.PropertyType)) continue;
                    try { var v = p.GetValue(holder, null); if (IsAlive(v)) return v; } catch { }
                }
                foreach (var fi in t.GetFields(f))
                {
                    if (!wanted.IsAssignableFrom(fi.FieldType)) continue;
                    try { var v = fi.GetValue(holder); if (IsAlive(v)) return v; } catch { }
                }
            }
            catch { }
            return null;
        }

        private static bool IsAlive(object v)
        {
            if (v == null) return false;
            if (v is UnityEngine.Object uo) return uo != null; // Unity's destroyed-object check
            return true;
        }

        /// <summary>True when running under MelonLoader's IL2CPP runtime (interop assemblies loaded).</summary>
        public static bool IsIl2Cpp => _il2cppTypeClass != null;
        private static readonly Type _il2cppTypeClass = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a.GetName().Name == "Il2CppInterop.Runtime")
            .Select(a => a.GetType("Il2CppInterop.Runtime.Il2CppType", false))
            .FirstOrDefault(t => t != null);

        private static object FindUnityObject(Type type)
        {
            if (!IsIl2Cpp)
            {
                // Mono: UnityEngine.Object.FindObjectOfType(type). Called by reflection because the IL2CPP
                // interop assemblies do not have this System.Type overload, and the code must compile against both.
                var monoFind = typeof(UnityEngine.Object).GetMethod("FindObjectOfType", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                var obj = monoFind?.Invoke(null, new object[] { type }) as UnityEngine.Object;
                return obj == null ? null : obj;
            }

            // IL2CPP, done by reflection so one source file builds for both runtimes:
            //   var il2Type = Il2CppType.From(type, false);
            //   var obj = UnityEngine.Object.FindObjectOfType(il2Type);
            //   return new T(obj.Pointer);
            var from = _il2cppTypeClass.GetMethod("From", new[] { typeof(Type), typeof(bool) });
            var il2Type = from?.Invoke(null, new object[] { type, false });
            if (il2Type == null) return null;
            var find = typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "FindObjectOfType" && !m.IsGenericMethod
                                     && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsInstanceOfType(il2Type));
            var found = find?.Invoke(null, new[] { il2Type }) as UnityEngine.Object;
            if (found == null) return null;
            var ptr = (IntPtr)found.GetType().GetProperty("Pointer").GetValue(found, null);
            return Activator.CreateInstance(type, ptr); // wrap the native object in the managed interop type
        }

        // ------------------------------------------------------------------ multiplying values

        private static readonly string[] NotAResource = { "Text", "UI", "Label", "Display", "Mult", "Gain", "PerSec", "Rate", "Total", "Max", "Best", "Highest",
                                                          "Lifetime", "Cost", "Price", "Required", "Req", "Bonus", "Button", "Color", "Format", "Prev", "Last", "Old", "Boost", "Upgrade" };
        private static readonly string[] UiTypeWords = { "UI", "Text", "View", "Display", "Popup", "Tooltip", "Panel", "Button", "Window", "Label" };

        // Never touch store/purchase/platform code: e.g. IAPManager.STEAM_SOULS_PACK_1 is a shop product id,
        // and changing it crashes the shop.
        private static readonly string[] BlockedTypeWords = { "IAP", "Steam", "Store", "Shop", "Purchase", "Product", "Billing", "Payment", "Iap",
                                                              "Analytics", "Cloud", "Platform", "Leaderboard", "Localization", "Advert", "Ads" };
        private static readonly string[] BlockedNameWords = { "Pack", "Purchase", "IAP", "Iap", "Steam", "Product", "Sku", "SKU", "Price", "Cost", "Reward",
                                                              "Bundle", "Offer", "Key", "Url", "URL" };

        private static bool IsBlockedType(Type t) =>
            BlockedTypeWords.Any(w => t.Name.IndexOf(w, StringComparison.Ordinal) >= 0);

        /// <summary>Names that look like ids or constants rather than a player's resource.</summary>
        private static bool IsBlockedName(string name)
        {
            if (BlockedNameWords.Any(w => name.IndexOf(w, StringComparison.Ordinal) >= 0)) return true;
            if (name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("ID", StringComparison.Ordinal) || name.EndsWith("_id", StringComparison.Ordinal)) return true;
            // CONSTANT_STYLE names (all capitals, digits and underscores)
            bool hasLetter = false;
            foreach (var c in name)
            {
                if (char.IsLower(c)) return false;
                if (char.IsLetter(c)) hasLetter = true;
            }
            return hasLetter && name.Length > 2;
        }

        public enum Op { Multiply, Add }

        /// <summary>Game fields/properties that look like they hold a resource (e.g. "souls"), best first, each with a live object.</summary>
        private static IEnumerable<(MemberInfo member, object inst)> LiveResources(string overrideSpec, string keyword, string[] exactNames, string[] typeHints, Op op)
        {
            IEnumerable<MemberInfo> candidates;
            if (!string.IsNullOrEmpty(overrideSpec))
            {
                int dot = overrideSpec.LastIndexOf('.');
                var t = dot > 0 ? FindType(overrideSpec.Substring(0, dot)) : null;
                var name = dot > 0 ? overrideSpec.Substring(dot + 1) : overrideSpec;
                candidates = t == null ? Enumerable.Empty<MemberInfo>() : SafeMembers(t).Where(m => m.Name == name);
            }
            else
            {
                var all = GameTypes.Where(t => !UiTypeWords.Any(w => t.Name.IndexOf(w, StringComparison.Ordinal) >= 0) && !IsBlockedType(t))
                                   .SelectMany(SafeMembers)
                                   .Where(m => !IsBlockedName(m.Name) && IsWritable(m) && CanApply(MemberType(m), op))
                                   .ToList();
                int TypeScore(MemberInfo m) => -typeHints.Count(h => m.DeclaringType.Name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0);
                var exact = all.Where(m => exactNames.Any(n => Strip(m.Name).Equals(n, StringComparison.OrdinalIgnoreCase)))
                               .OrderBy(m => Array.FindIndex(exactNames, n => Strip(m.Name).Equals(n, StringComparison.OrdinalIgnoreCase)))
                               .ThenBy(TypeScore);
                // Fuzzy matches must *start* with the keyword (soulsAmount, currentSouls), not just contain it.
                var fuzzy = all.Where(m =>
                                       {
                                           var n = Strip(m.Name);
                                           if (n.StartsWith("current", StringComparison.OrdinalIgnoreCase)) n = n.Substring(7);
                                           return n.StartsWith(keyword, StringComparison.OrdinalIgnoreCase);
                                       })
                               .Where(m => !NotAResource.Any(w => m.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                               .OrderBy(TypeScore).ThenBy(m => m.Name.Length);
                candidates = exact.Concat(fuzzy).Distinct();
            }

            foreach (var m in candidates)
            {
                bool isStatic = m is FieldInfo f ? f.IsStatic : (((PropertyInfo)m).GetGetMethod(true)?.IsStatic ?? false);
                object inst = null;
                if (!isStatic) { inst = FindInstance(m.DeclaringType); if (inst == null) continue; }
                object v;
                try { v = GetValue(m, inst); } catch { continue; }
                if (v == null) continue;
                yield return (m, inst);
            }
        }

        /// <summary>Multiplies or adds to the first live game value matching the names. Returns "Member: before -> after", or null.</summary>
        public static string ModifyResource(string overrideSpec, string keyword, string[] exactNames, string[] typeHints, Op op, double amount)
        {
            foreach (var (m, inst) in LiveResources(overrideSpec, keyword, exactNames, typeHints, op))
            {
                var before = GetValue(m, inst);
                var beforeText = ToText(before);
                var change = new Change(m, inst, before, beforeText); // copy taken before anything is changed
                if (!TryApply(before, MemberType(m), op, amount, out var after)) continue;
                SetValue(m, inst, after);
                var afterText = ToText(GetValue(m, inst));
                if (afterText == beforeText)
                {
                    // The write didn't stick (read-only in practice, or a copy). Put it back and try the next candidate.
                    try { SetValue(m, inst, change.Before); } catch { }
                    Log?.Warning($"{Describe(m)} did not change when written; skipped.");
                    continue;
                }
                LastChange = change;
                return $"{Describe(m)}: {beforeText} -> {afterText}";
            }
            return null;
        }

        /// <summary>Records the current value of the resource ModifyResource would change, without changing it.</summary>
        public static Change SnapshotResource(string overrideSpec, string keyword, string[] exactNames, string[] typeHints, Op op)
        {
            foreach (var (m, inst) in LiveResources(overrideSpec, keyword, exactNames, typeHints, op))
            {
                var v = GetValue(m, inst);
                return new Change(m, inst, v, ToText(v));
            }
            return null;
        }

        public static string MultiplyResource(string overrideSpec, string keyword, string[] exactNames, string[] typeHints, double factor) =>
            ModifyResource(overrideSpec, keyword, exactNames, typeHints, Op.Multiply, factor);

        /// <summary>Current value (as text) of the resource ModifyResource would change, or null if none is found.</summary>
        public static string ReadResource(string overrideSpec, string keyword, string[] exactNames, string[] typeHints, Op op)
        {
            foreach (var (m, inst) in LiveResources(overrideSpec, keyword, exactNames, typeHints, op))
            {
                try { return Convert.ToString(GetValue(m, inst), System.Globalization.CultureInfo.InvariantCulture); } catch { }
            }
            return null;
        }

        private static string Strip(string n)
        {
            if (n.StartsWith("m_")) n = n.Substring(2);
            return n.TrimStart('_');
        }

        private static Type MemberType(MemberInfo m) => m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;

        private static bool IsWritable(MemberInfo m) =>
            m is FieldInfo f ? !f.IsLiteral && !f.IsInitOnly
                             : ((PropertyInfo)m).CanWrite && ((PropertyInfo)m).CanRead && ((PropertyInfo)m).GetIndexParameters().Length == 0;

        private static object GetValue(MemberInfo m, object inst) =>
            m is FieldInfo f ? f.GetValue(inst) : ((PropertyInfo)m).GetValue(inst, null);

        private static void SetValue(MemberInfo m, object inst, object v)
        {
            if (m is FieldInfo f) f.SetValue(inst, v); else ((PropertyInfo)m).SetValue(inst, v, null);
        }

        private static readonly Type[] Primitives = { typeof(double), typeof(float), typeof(decimal), typeof(long), typeof(ulong), typeof(int), typeof(uint) };

        private static bool CanApply(Type t, Op op) => Primitives.Contains(t) || ArithOp(t, op) != null || NumericConversions(t) != null;

        private static readonly string[] MultiplyNames = { "op_Multiply", "Multiply", "Mul", "Times" };
        private static readonly string[] AddNames = { "op_Addition", "Add", "Plus" };

        private static MethodInfo ArithOp(Type t, Op op)
        {
            if (t.IsPrimitive || t == typeof(string) || t == typeof(object)) return null;
            var names = op == Op.Multiply ? MultiplyNames : AddNames;
            try
            {
                return t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                    .Where(m => names.Contains(m.Name) && m.ReturnType == t)
                    .Where(m =>
                    {
                        var ps = m.GetParameters();
                        if (m.IsStatic) return ps.Length == 2 && ps[0].ParameterType == t && (Primitives.Contains(ps[1].ParameterType) || ps[1].ParameterType == t);
                        return ps.Length == 1 && (Primitives.Contains(ps[0].ParameterType) || ps[0].ParameterType == t);
                    })
                    .OrderBy(m => m.GetParameters().Last().ParameterType == typeof(double) ? 0 : 1)
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>
        /// For wrappers such as ObscuredInt / ObscuredDouble (anti-cheat types): a conversion to a plain number and back.
        /// Item1: wrapper -> number, Item2: number -> wrapper, Item3: the number type.
        /// </summary>
        private static readonly Type[] ConversionTypes = { typeof(double), typeof(float), typeof(long), typeof(int) };

        private static Tuple<MethodInfo, MethodInfo, Type> NumericConversions(Type t)
        {
            if (t.IsPrimitive || t == typeof(string) || t == typeof(object) || t.IsEnum) return null;
            try
            {
                var ops = t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "op_Implicit" || m.Name == "op_Explicit").ToList();
                foreach (var nt in ConversionTypes)
                {
                    var to = ops.FirstOrDefault(m => m.ReturnType == nt && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == t);
                    var from = ops.FirstOrDefault(m => m.ReturnType == t && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == nt);
                    if (to != null && from != null) return Tuple.Create(to, from, nt);
                }
            }
            catch { }
            return null;
        }

        /// <summary>Converts a double to the given number type, clamping to its range.</summary>
        private static object ToNumber(double d, Type nt)
        {
            if (nt == typeof(double)) return d;
            if (nt == typeof(float)) return (float)Math.Max(Math.Min(d, float.MaxValue), float.MinValue);
            if (nt == typeof(long)) return (long)Math.Max(Math.Min(d, long.MaxValue), long.MinValue);
            return (int)Math.Max(Math.Min(d, int.MaxValue), int.MinValue);
        }

        private static bool TryApply(object v, Type t, Op op, double x, out object result)
        {
            result = null;
            double Calc(double a) => op == Op.Multiply ? a * x : a + x;
            if (t == typeof(double)) result = Calc((double)v);
            else if (t == typeof(float)) result = (float)Calc((float)v);
            else if (t == typeof(decimal)) result = op == Op.Multiply ? (decimal)v * (decimal)x : (decimal)v + (decimal)x;
            else if (t == typeof(long)) result = (long)Math.Min(Calc((long)v), long.MaxValue);
            else if (t == typeof(ulong)) result = (ulong)Math.Min(Calc((ulong)v), ulong.MaxValue);
            else if (t == typeof(int)) result = (int)Math.Min(Calc((int)v), int.MaxValue);
            else if (t == typeof(uint)) result = (uint)Math.Min(Calc((uint)v), uint.MaxValue);
            if (result != null) return true;

            var method = ArithOp(t, op);
            if (method != null)
            {
                var argType = method.GetParameters().Last().ParameterType;
                object arg = argType == t ? MakeArg(argType, x) : Convert.ChangeType(x, argType);
                if (arg == null) return false;
                result = method.IsStatic ? method.Invoke(null, new[] { v, arg }) : method.Invoke(v, new[] { arg });
                // Some "Add" methods mutate in place and return the same object; either way, result is the new value.
                return result != null;
            }

            var conv = NumericConversions(t);
            if (conv != null)
            {
                var d = Convert.ToDouble(conv.Item1.Invoke(null, new[] { v }), System.Globalization.CultureInfo.InvariantCulture);
                result = conv.Item2.Invoke(null, new[] { ToNumber(Calc(d), conv.Item3) });
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ undo

        /// <summary>A value as it was before the mod changed it.</summary>
        public sealed class Change
        {
            public readonly MemberInfo Member;
            public readonly object Instance;
            public readonly object Before;
            public readonly string BeforeText;

            public Change(MemberInfo member, object instance, object before, string beforeText)
            {
                Member = member; Instance = instance; BeforeText = beforeText;
                // Reference-type numbers (e.g. IL2CPP big-number classes) may be changed in place by the game,
                // so keep a copy built from the text when the type can parse it.
                Before = CopyValue(MemberType(member), before, beforeText);
            }

            public string Name => Member.DeclaringType.Name + "." + Member.Name;
        }

        /// <summary>The most recent value change made by the mod (multiply, add, or editor set).</summary>
        public static Change LastChange;

        /// <summary>Puts the last changed value back. Returns "Member: now -> restored".</summary>
        public static string Undo()
        {
            var c = LastChange ?? throw new InvalidOperationException("Nothing to undo.");
            var now = ToText(GetValue(c.Member, c.Instance));
            SetValue(c.Member, c.Instance, c.Before);
            LastChange = null;
            return $"{c.Name}: {now} -> {ToText(GetValue(c.Member, c.Instance))}";
        }

        private static object CopyValue(Type t, object v, string text)
        {
            if (v == null || t.IsValueType || t == typeof(string)) return v; // boxed copies are already independent
            try { var parsed = ParseValue(t, text); if (parsed != null) return parsed; } catch { }
            return v;
        }

        // ------------------------------------------------------------------ value editor

        public static string ToText(object v)
        {
            if (v == null) return "null";
            try
            {
                var conv = NumericConversions(v.GetType());
                if (conv != null) v = conv.Item1.Invoke(null, new[] { v });
            }
            catch { }
            return Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Finds a field/property from "TypeName.MemberName" plus a live object that owns it.</summary>
        public static (MemberInfo member, object inst) ResolveMember(string spec)
        {
            spec = (spec ?? "").Trim();
            int dot = spec.LastIndexOf('.');
            if (dot <= 0) throw new ArgumentException("Enter the member as TypeName.MemberName, e.g. PlayerData.souls (see 'Dump game members').");
            var type = FindType(spec.Substring(0, dot)) ?? throw new ArgumentException($"Type '{spec.Substring(0, dot)}' not found.");
            var name = spec.Substring(dot + 1);
            var member = SafeMembersFlat(type).FirstOrDefault(m => m.Name == name)
                         ?? SafeMembersFlat(type).FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                         ?? throw new ArgumentException($"'{type.Name}' has no field or property '{name}'.");
            bool isStatic = member is FieldInfo f ? f.IsStatic : (((PropertyInfo)member).GetGetMethod(true)?.IsStatic ?? false);
            object inst = null;
            if (!isStatic)
            {
                inst = FindInstance(type);
                if (inst == null) throw new InvalidOperationException($"No live {type.Name} found (is a save loaded?).");
            }
            return (member, inst);
        }

        private static IEnumerable<MemberInfo> SafeMembersFlat(Type t)
        {
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
            try
            {
                return t.GetFields(f).Cast<MemberInfo>()
                    .Concat(t.GetProperties(f).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead));
            }
            catch { return Enumerable.Empty<MemberInfo>(); }
        }

        public static string ReadMember(string spec)
        {
            var (m, inst) = ResolveMember(spec);
            return ToText(GetValue(m, inst));
        }

        /// <summary>Sets a member from text. Numbers like 1e300 or 1,000,000 work; big-number types use their own Parse when available.</summary>
        public static string WriteMember(string spec, string text)
        {
            var (m, inst) = ResolveMember(spec);
            if (!IsWritable(m)) throw new InvalidOperationException($"{m.Name} is read-only.");
            var t = MemberType(m);
            var value = ParseValue(t, text) ?? throw new FormatException($"Can't turn '{text}' into a {t.Name}.");
            var before = GetValue(m, inst);
            LastChange = new Change(m, inst, before, ToText(before));
            SetValue(m, inst, value);
            return $"{m.DeclaringType.Name}.{m.Name}: {LastChange.BeforeText} -> {ToText(GetValue(m, inst))}";
        }

        private static object ParseValue(Type t, string text)
        {
            text = (text ?? "").Trim();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (t == typeof(string)) return text;
            if (t == typeof(bool)) return text == "1" || text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("on", StringComparison.OrdinalIgnoreCase);
            if (t.IsEnum) return Enum.Parse(t, text, true);

            // A type's own Parse(string) handles values beyond double's range (e.g. BigDouble "1e500").
            if (!t.IsPrimitive && t != typeof(decimal))
            {
                var parse = t.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                if (parse != null && parse.ReturnType == t)
                {
                    try { return parse.Invoke(null, new object[] { text }); } catch { }
                }
            }

            if (!double.TryParse(text.Replace(",", "").Replace("_", ""), System.Globalization.NumberStyles.Float, inv, out var d))
                return null;
            if (t == typeof(double)) return d;
            if (t == typeof(float)) return (float)d;
            if (t == typeof(decimal)) return (decimal)d;
            if (t == typeof(long)) return (long)Math.Max(Math.Min(d, long.MaxValue), long.MinValue);
            if (t == typeof(ulong)) return (ulong)Math.Max(Math.Min(d, ulong.MaxValue), 0);
            if (t == typeof(int)) return (int)Math.Max(Math.Min(d, int.MaxValue), int.MinValue);
            if (t == typeof(uint)) return (uint)Math.Max(Math.Min(d, uint.MaxValue), 0);
            if (t == typeof(short)) return (short)Math.Max(Math.Min(d, short.MaxValue), short.MinValue);
            if (t == typeof(byte)) return (byte)Math.Max(Math.Min(d, byte.MaxValue), 0);
            var conv = NumericConversions(t);
            if (conv != null) return conv.Item2.Invoke(null, new[] { ToNumber(d, conv.Item3) });
            var arg = MakeArg(t, d);
            return arg != null && t.IsInstanceOfType(arg) && !(t.IsValueType && arg.Equals(Activator.CreateInstance(t))) ? arg : null;
        }

        // ------------------------------------------------------------------ generic object access (works on IL2CPP interop objects)

        /// <summary>A game type by short name (e.g. "GameData"), or null.</summary>
        public static Type TypeByName(string name) => FindType(name);

        /// <summary>The live object of a game type by short name; throws with a clear message if there is none.</summary>
        public static object Live(string typeName)
        {
            var t = FindType(typeName) ?? throw new MissingMemberException($"Game type {typeName} not found (game updated?).");
            return FindInstance(t) ?? throw new InvalidOperationException($"No live {typeName} found (is a save loaded?).");
        }

        /// <summary>Reads a field/property (instance, or static when target is a Type). Case-insensitive.</summary>
        public static object Get(object target, string name)
        {
            var type = target as Type ?? target.GetType();
            var inst = target is Type ? null : target;
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy | BindingFlags.IgnoreCase;
            var p = type.GetProperty(name, f);
            if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(inst, null);
            var fi = type.GetField(name, f);
            if (fi != null) return fi.GetValue(inst);
            throw new MissingMemberException($"{type.Name} has no member {name}.");
        }

        public static void Set(object target, string name, object value)
        {
            var type = target.GetType();
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase;
            var p = type.GetProperty(name, f);
            if (p != null && p.CanWrite) { p.SetValue(target, value, null); return; }
            var fi = type.GetField(name, f) ?? throw new MissingMemberException($"{type.Name} has no writable member {name}.");
            fi.SetValue(target, value);
        }

        /// <summary>Calls a method by name (instance, or static when target is a Type), picking the overload that fits the arguments.</summary>
        public static object Call(object target, string name, params object[] args)
        {
            var type = target as Type ?? target.GetType();
            var inst = target is Type ? null : target;
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            var m = type.GetMethods(f).FirstOrDefault(x =>
            {
                if (x.Name != name || x.ContainsGenericParameters) return false;
                var ps = x.GetParameters();
                if (ps.Length != args.Length) return false;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (args[i] == null) { if (ps[i].ParameterType.IsValueType) return false; continue; }
                    if (!ps[i].ParameterType.IsInstanceOfType(args[i])) return false;
                }
                return true;
            }) ?? throw new MissingMethodException($"{type.Name}.{name} with {args.Length} argument(s) not found.");
            return m.Invoke(inst, args);
        }

        /// <summary>Items of a game collection (IL2CPP List/Dictionary/array, or a normal .NET one).</summary>
        public static List<object> Items(object coll)
        {
            var list = new List<object>();
            if (coll == null) return list;
            var t = coll.GetType();

            // Indexable lists and arrays: Count/Length + indexer.
            var countProp = t.GetProperty("Count") ?? t.GetProperty("Length");
            var indexer = t.GetProperties().FirstOrDefault(p => p.GetIndexParameters().Length == 1 && p.GetIndexParameters()[0].ParameterType == typeof(int));
            bool isDictionary = t.GetProperty("Keys") != null; // a Dictionary<int,...> indexer takes keys, not positions
            if (countProp != null && indexer != null && !isDictionary)
            {
                int n = Convert.ToInt32(countProp.GetValue(coll, null));
                for (int i = 0; i < n; i++) list.Add(indexer.GetValue(coll, new object[] { i }));
                return list;
            }

            // Anything enumerable: GetEnumerator / MoveNext / Current (IL2CPP collections don't implement .NET IEnumerable).
            var getEnum = t.GetMethod("GetEnumerator", Type.EmptyTypes);
            if (getEnum != null)
            {
                var en = getEnum.Invoke(coll, null);
                var et = en.GetType();
                var moveNext = et.GetMethod("MoveNext", Type.EmptyTypes);
                var current = et.GetProperty("Current");
                while ((bool)moveNext.Invoke(en, null)) list.Add(current.GetValue(en, null));
                return list;
            }
            if (coll is System.Collections.IEnumerable e)
                foreach (var o in e) list.Add(o);
            return list;
        }

        /// <summary>An int from a game value (plain int, enum, boxed IL2CPP Int32, ObscuredInt...); null if it isn't one.</summary>
        public static int? ToInt(object o)
        {
            if (o == null) return null;
            if (o is int i) return i;
            if (o is Enum) return Convert.ToInt32(o);
            if (o is long || o is short || o is byte || o is uint) return Convert.ToInt32(o);
            try { var conv = NumericConversions(o.GetType()); if (conv != null && conv.Item3 == typeof(int)) return (int)conv.Item1.Invoke(null, new[] { o }); } catch { }
            try { var v = Get(o, "m_value"); if (v is int mv) return mv; } catch { }
            return null;
        }

        /// <summary>A double from a game number (BigDouble via its text form, wrappers via conversion); null if unknown.</summary>
        public static double? ToDouble(object o)
        {
            if (o == null) return null;
            if (o is double d) return d;
            if (o is float || o is int || o is long) return Convert.ToDouble(o);
            if (double.TryParse(ToText(o), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)) return x;
            return null;
        }

        // ------------------------------------------------------------------ availability checks

        /// <summary>
        /// Finds a no-argument bool method or property that says whether something is possible,
        /// e.g. CanInfinity(). Returns null if the game has no such check.
        /// </summary>
        public static Func<bool> FindBoolCheck(string overrideSpec, string[] names, string[] typeHints)
        {
            MethodInfo getter = null;
            if (!string.IsNullOrEmpty(overrideSpec))
            {
                int dot = overrideSpec.LastIndexOf('.');
                var type = dot > 0 ? FindType(overrideSpec.Substring(0, dot)) : null;
                var name = dot > 0 ? overrideSpec.Substring(dot + 1) : overrideSpec;
                getter = type?.GetMethods(All).FirstOrDefault(m => (m.Name == name || m.Name == "get_" + name) && IsBoolCheck(m));
            }
            if (getter == null)
            {
                var methods = GameTypes.SelectMany(SafeMethods).Where(IsBoolCheck).ToList();
                foreach (var n in names)
                {
                    getter = methods.Where(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase) || m.Name.Equals("get_" + n, StringComparison.OrdinalIgnoreCase))
                                    .OrderByDescending(m => typeHints.Count(h => m.DeclaringType.Name.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0))
                                    .FirstOrDefault();
                    if (getter != null) break;
                }
            }
            if (getter == null) return null;

            var g = getter;
            Log.Msg("Availability check: " + Describe(g));
            return () =>
            {
                object target = null;
                if (!g.IsStatic)
                {
                    target = FindInstance(g.DeclaringType);
                    if (target == null) return false;
                }
                return (bool)g.Invoke(target, g.GetParameters().Select(p => MakeArg(p, 0)).ToArray());
            };
        }

        private static bool IsBoolCheck(MethodInfo m) =>
            m.ReturnType == typeof(bool) && !m.ContainsGenericParameters && m.GetParameters().All(p => p.IsOptional);

        // ------------------------------------------------------------------ boolean flags

        /// <summary>Sets every matching bool field/property (static and on live instances) to the given value.</summary>
        public static List<string> SetBoolFlags(string overrideSpec, Type preferredType, string[] mustContainAll, string[] mustContainAny, bool value)
        {
            var changed = new List<string>();
            IEnumerable<(Type type, MemberInfo member)> candidates;

            if (!string.IsNullOrEmpty(overrideSpec))
            {
                int dot = overrideSpec.LastIndexOf('.');
                var t = dot > 0 ? FindType(overrideSpec.Substring(0, dot)) : null;
                var name = dot > 0 ? overrideSpec.Substring(dot + 1) : overrideSpec;
                candidates = t == null
                    ? Enumerable.Empty<(Type, MemberInfo)>()
                    : t.GetMembers(All).Where(m => m.Name == name).Select(m => (t, m));
            }
            else
            {
                var types = preferredType != null ? new[] { preferredType }.Concat(GameTypes.Where(x => x != preferredType)) : GameTypes;
                candidates = types.SelectMany(t => SafeMembers(t).Select(m => (t, m)))
                    .Where(x => Contains(x.m.Name, mustContainAll)
                                && (mustContainAny.Length == 0 || mustContainAny.Any(k => x.m.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)));
            }

            foreach (var (type, member) in candidates)
            {
                try
                {
                    if (member is FieldInfo fi && fi.FieldType == typeof(bool) && !fi.IsLiteral && !fi.IsInitOnly)
                    {
                        if (fi.IsStatic) fi.SetValue(null, value);
                        else { var inst = FindInstance(type); if (inst == null) continue; fi.SetValue(inst, value); }
                        changed.Add(Describe(fi));
                    }
                    else if (member is PropertyInfo pi && pi.PropertyType == typeof(bool) && pi.CanWrite && pi.GetIndexParameters().Length == 0)
                    {
                        var setter = pi.GetSetMethod(true);
                        if (setter.IsStatic) pi.SetValue(null, value, null);
                        else { var inst = FindInstance(type); if (inst == null) continue; pi.SetValue(inst, value, null); }
                        changed.Add(Describe(pi));
                    }
                }
                catch (Exception e) { Log.Warning($"Could not set {Describe(member)}: {e.InnerException?.Message ?? e.Message}"); }
            }
            return changed.Distinct().ToList();
        }

        private static IEnumerable<MemberInfo> SafeMembers(Type t)
        {
            try { return t.GetFields(All).Cast<MemberInfo>().Concat(t.GetProperties(All)); } catch { return Enumerable.Empty<MemberInfo>(); }
        }

        // ------------------------------------------------------------------ diagnostics

        private static readonly string[] DumpKeywords = { "Debug", "Cheat", "Soul", "Score", "Stardust", "Point", "Infinity", "Eternity", "Unity", "Achievement", "Animal", "Prestige", "Reset", "Speed", "Flux", "TimeScale" };

        /// <summary>Writes every game method/field whose name matches a keyword, to help configure overrides.</summary>
        // Classes listed in full, whatever their member names (achievement ids, animal lists, the Unity zodiac choice...).
        private static readonly HashSet<string> FullDumpTypes = new HashSet<string>
        {
            "GameData", "GameController", "InventoryData", "InfinityData", "EternityData", "UnityData", "Const",
            "InfinityController", "EternityController", "UnityController", "Anticheat",
            "DisplayAchievements", "DisplayAchievementItem", "DisplayEternityAnimals", "DisplayEternityAnimalItem", "EternityAnimal",
            "DisplayAutoOrderAnimals", "DisplayZodiacChoice", "DisplayZodiacChoiceItem", "DisplayUnity", "UnityZodiac",
            "DisplayInfinity", "DisplayEternity", "DisplayTimeFlux", "DisplayMain", "SaveController", "BigDouble",
        };

        public static string Dump(string folder)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Revolution Idle Helper - member dump");
            sb.AppendLine("Put 'TypeName.MemberName' values from here into UserData/MelonPreferences.cfg under [RevolutionIdleHelper] to override auto-detection.");
            sb.AppendLine();
            foreach (var t in GameTypes.OrderBy(t => t.FullName))
            {
                var typeHit = DumpKeywords.Any(k => t.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                              || FullDumpTypes.Contains(t.Name);
                var lines = new List<string>();
                foreach (var m in SafeMethods(t))
                {
                    if (m.Name.StartsWith("NativeMethodInfoPtr", StringComparison.Ordinal)) continue;
                    if (typeHit || DumpKeywords.Any(k => m.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                        lines.Add("  method " + (m.IsStatic ? "static " : "") + m.ReturnType.Name + " " + m.Name + "(" +
                                  string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")");
                }
                foreach (var m in SafeMembers(t))
                {
                    if (m.Name.StartsWith("NativeFieldInfoPtr", StringComparison.Ordinal) || m.Name.StartsWith("NativeMethodInfoPtr", StringComparison.Ordinal)
                        || m.Name == "Il2CppClassPointer" || m.Name == "ObjectClass") continue;
                    var mt = m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
                    if (typeHit || DumpKeywords.Any(k => m.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                        lines.Add("  " + (m is FieldInfo ? "field " : "prop  ") + mt.Name + " " + m.Name);
                }
                if (lines.Count == 0) continue;
                sb.AppendLine(t.FullName);
                foreach (var l in lines.Distinct()) sb.AppendLine(l);
                sb.AppendLine();
            }
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "RevolutionIdleHelper_dump.txt");
            File.WriteAllText(path, sb.ToString());
            return path;
        }
    }
}
