using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;

namespace ProcessionDevMenu
{
    /// <summary>
    /// Finds game types by name at runtime in the generated interop assembly (TugOfWar.Runtime),
    /// and reads/writes/calls members by name. Everything is wrapped so a wrong name logs instead of crashing.
    /// </summary>
    public static class Il2Reflect
    {
        static readonly Dictionary<string, Type> Cache = new Dictionary<string, Type>();
        const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        static readonly string[] SkipPrefixes =
        {
            "System", "Microsoft", "mscorlib", "netstandard", "Unity", "Il2Cpp", "BepInEx", "0Harmony", "Mono", "Newtonsoft",
            "Cpp2IL", "AssetRipper", "AsmResolver", "Iced", "Disarm", "Gee.", "Rewired", "DOTween", "TextMeshPro", "Cinemachine",
            "Steamworks", "Facepunch", "FMOD", "ProcessionDevMenu"
        };

        /// <summary>Assemblies that hold the game's own code.</summary>
        public static IEnumerable<Assembly> GameAssembliesPublic()
        {
            var all = AppDomain.CurrentDomain.GetAssemblies();
            var main = all.Where(a => a.GetName().Name == "TugOfWar.Runtime").ToList();
            if (main.Count > 0) return main;
            return all.Where(a =>
            {
                var n = a.GetName().Name;
                return n == "Assembly-CSharp" || !SkipPrefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            });
        }

        static IEnumerable<Assembly> GameAssemblies() => GameAssembliesPublic();

        public static Type FindType(string name)
        {
            if (string.IsNullOrEmpty(name) || name.StartsWith("TODO")) return null;
            if (Cache.TryGetValue(name, out var cached)) return cached;
            Type found = null;
            foreach (var asm in GameAssemblies())
            {
                try
                {
                    found = asm.GetType(name) ?? asm.GetTypes().FirstOrDefault(t => t.FullName == name || t.Name == name);
                    if (found != null) break;
                }
                catch (ReflectionTypeLoadException) { }
                catch (Exception) { }
            }
            Cache[name] = found;
            return found;
        }

        public static MethodInfo[] FindMethods(string typeName, string methodName)
        {
            var t = FindType(typeName);
            if (t == null || string.IsNullOrEmpty(methodName)) return Array.Empty<MethodInfo>();
            return t.GetMethods(All).Where(m => m.Name == methodName && m.DeclaringType == t).ToArray();
        }

        public static IEnumerable<Type> SearchTypes(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;
            foreach (var asm in GameAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                    if (t.FullName != null && t.FullName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                        yield return t;
            }
        }

        public static void DumpType(Type t)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== {t.FullName} : {t.BaseType?.FullName} ===");
            foreach (var p in t.GetProperties(All).Where(p => p.DeclaringType == t))
                sb.AppendLine($"  prop    {(p.GetMethod?.IsStatic == true ? "static " : "")}{p.PropertyType.Name} {p.Name}");
            foreach (var m in t.GetMethods(All).Where(m => m.DeclaringType == t && !m.IsSpecialName))
                sb.AppendLine($"  method  {(m.IsStatic ? "static " : "")}{m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name))})");
            Plugin.Logger.LogInfo(sb.ToString());
        }

        // ---- reading / writing / calling by name ----

        public static object Get(object target, string member)
        {
            if (target == null) return null;
            try
            {
                var t = target.GetType();
                var p = t.GetProperty(member, All);
                if (p != null) return p.GetValue(target);
                return t.GetField(member, All)?.GetValue(target);
            }
            catch (Exception e) { Fail("Get " + member, e); return null; }
        }

        public static bool Set(object target, string member, object value)
        {
            if (target == null) return false;
            try
            {
                var t = target.GetType();
                var p = t.GetProperty(member, All);
                if (p != null && p.CanWrite) { p.SetValue(target, value); return true; }
                var f = t.GetField(member, All);
                if (f != null) { f.SetValue(target, value); return true; }
            }
            catch (Exception e) { Fail("Set " + member, e); }
            return false;
        }

        public static object GetStatic(string typeName, string member)
        {
            try
            {
                var t = FindType(typeName);
                if (t == null) return null;
                var p = t.GetProperty(member, All);
                if (p != null) return p.GetValue(null);
                return t.GetField(member, All)?.GetValue(null);
            }
            catch (Exception e) { Fail("GetStatic " + typeName + "." + member, e); return null; }
        }

        public static bool SetStatic(string typeName, string member, object value)
        {
            try
            {
                var t = FindType(typeName);
                var p = t?.GetProperty(member, All);
                if (p != null && p.CanWrite) { p.SetValue(null, value); return true; }
            }
            catch (Exception e) { Fail("SetStatic " + typeName + "." + member, e); }
            return false;
        }

        public static object Call(object target, string method, params object[] args)
        {
            if (target == null) return null;
            try
            {
                var m = target.GetType().GetMethods(All).FirstOrDefault(x => x.Name == method && !x.IsStatic && x.GetParameters().Length == args.Length);
                return m?.Invoke(target, args);
            }
            catch (Exception e) { Fail("Call " + method, e); return null; }
        }

        public static object CallStatic(string typeName, string method, params object[] args)
        {
            try
            {
                var t = FindType(typeName);
                var m = t?.GetMethods(All).FirstOrDefault(x => x.Name == method && x.IsStatic && x.GetParameters().Length == args.Length);
                return m?.Invoke(null, args);
            }
            catch (Exception e) { Fail("CallStatic " + typeName + "." + method, e); return null; }
        }

        /// <summary>Enumerates an Il2Cpp list / set / read-only list.</summary>
        public static IEnumerable<object> Enumerate(object coll)
        {
            if (coll == null) yield break;
            if (coll is System.Collections.IEnumerable en && !(coll is string))
            {
                foreach (var o in en) yield return o;
                yield break;
            }
            var t = coll.GetType();
            var cnt = t.GetProperty("Count", All)?.GetValue(coll);
            var item = t.GetMethod("get_Item", All);
            if (cnt is int n && item != null)
            {
                for (int i = 0; i < n; i++) yield return item.Invoke(coll, new object[] { i });
                yield break;
            }
            var len = t.GetProperty("Length", All)?.GetValue(coll);
            if (len is int ln && item != null)
            {
                for (int i = 0; i < ln; i++) yield return item.Invoke(coll, new object[] { i });
                yield break;
            }
            // (No generic IEnumerator walk: on some Il2Cpp collections it reads bad memory and crashes the game.)
        }

        /// <summary>First live instance of a MonoBehaviour-derived game type (e.g. GameDirector).</summary>
        public static object FindObject(string typeName)
        {
            var t = FindType(typeName);
            if (t == null) return null;
            foreach (var name in new[] { "FindObjectOfType", "FindFirstObjectByType", "FindAnyObjectByType" })
            {
                try
                {
                    var m = typeof(UnityEngine.Object).GetMethods().FirstOrDefault(x => x.Name == name && x.IsGenericMethod && x.GetParameters().Length == 0);
                    if (m == null) continue;
                    var r = m.MakeGenericMethod(t).Invoke(null, null);
                    if (r != null) return r;
                }
                catch (Exception) { }
            }
            return null;
        }

        static readonly HashSet<string> _findWarned = new HashSet<string>();

        /// <summary>All live objects of a game MonoBehaviour type (e.g. every unit on the field).</summary>
        public static List<T> FindAll<T>() where T : UnityEngine.Object
        {
            var result = new List<T>();
            foreach (var name in new[] { "FindObjectsByType", "FindObjectsOfType" })
            {
                foreach (var m in typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.Name != name || !m.IsGenericMethodDefinition) continue;
                    var ps = m.GetParameters();
                    object[] args;
                    if (ps.Length == 0) args = null;
                    else if (ps.Length == 1 && ps[0].ParameterType.IsEnum) args = new[] { Enum.ToObject(ps[0].ParameterType, 0) };
                    else if (ps.Length == 1 && ps[0].ParameterType == typeof(bool)) args = new object[] { false };
                    else continue;
                    try
                    {
                        var res = m.MakeGenericMethod(typeof(T)).Invoke(null, args);
                        if (res is System.Collections.IEnumerable en)
                        {
                            foreach (var o in en) if (o is T t) result.Add(t);
                            return result;
                        }
                    }
                    catch (Exception e)
                    {
                        if (_findWarned.Add(name + ps.Length)) Plugin.Logger.LogWarning($"[Reflect] {name} failed: {(e.InnerException ?? e).Message}");
                    }
                }
            }
            return result;
        }

        /// <summary>Finds a property on 'target' whose type is named typeName (e.g. the EscalationSystem inside a BattleController).</summary>
        public static object FindMemberOfTypeName(object target, string typeName)
        {
            if (target == null) return null;
            for (var t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (var p in t.GetProperties(All | BindingFlags.DeclaredOnly))
                {
                    try
                    {
                        if (p.PropertyType.Name != typeName || !p.CanRead || p.GetIndexParameters().Length != 0) continue;
                        var v = p.GetValue(target);
                        if (v != null) return v;
                    }
                    catch (Exception) { }
                }
            }
            return null;
        }

        static readonly HashSet<string> _failed = new HashSet<string>();
        static void Fail(string what, Exception e)
        {
            if (_failed.Add(what)) Plugin.Logger.LogWarning($"[Reflect] {what} failed: {(e.InnerException ?? e).Message}");
        }
    }
}
