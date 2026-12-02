using System.Reflection;
using System.Runtime.Loader;

namespace Tsheet.PublicApi.Tests;

/// <summary>Loads a second, isolated copy of Tsheet.Core.dll/Tsheet.Formula.dll -- the
/// netstandard2.1 build -- alongside the net10.0 copy this test project's own ProjectReferences
/// already loaded, and renders both into comparable "public API surface" text so a test can
/// assert one is a subset of the other (task015 B1/B2). An isolated <see cref="AssemblyLoadContext"/>
/// is needed because both builds share the same assembly simple name ("Tsheet.Core" /
/// "Tsheet.Formula") -- loading the second copy into the default context would collide with (or
/// silently resolve to) the first.</summary>
internal static class ApiSurface
{
    /// <summary>Walks up from the test assembly's own output directory to find the repo root
    /// (identified by Tsheet.slnx), rather than hard-coding a relative path -- robust to whether
    /// the build is Debug/Release and to exactly how many bin/obj directories deep the test host
    /// places this assembly.</summary>
    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Tsheet.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException($"Could not find Tsheet.slnx above {AppContext.BaseDirectory}.");
    }

    /// <summary>The Debug/Release segment of this test assembly's own bin path, so the
    /// netstandard2.1 sibling build is looked up under the same configuration this test run used
    /// (set by <c>BuildNetStandardSurface</c> in the csproj, via <c>Configuration=$(Configuration)</c>).</summary>
    private static string CurrentConfiguration()
    {
        string[] parts = AppContext.BaseDirectory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        int binIndex = Array.LastIndexOf(parts, "bin");
        if (binIndex < 0 || binIndex + 1 >= parts.Length)
        {
            throw new InvalidOperationException($"Could not find a 'bin/<Configuration>' segment in {AppContext.BaseDirectory}.");
        }
        return parts[binIndex + 1];
    }

    private static string NetStandardDllPath(string projectName)
    {
        string repoRoot = FindRepoRoot();
        string path = Path.Combine(repoRoot, "src", projectName, "bin", CurrentConfiguration(), "netstandard2.1", projectName + ".dll");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"netstandard2.1 build of {projectName} not found at {path}. " +
                "Expected the csproj's BuildNetStandardSurface target to have produced it.", path);
        }
        return path;
    }

    private sealed class IsolatedLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, string> _explicitPaths;

        public IsolatedLoadContext(IReadOnlyDictionary<string, string> explicitPaths)
            : base(name: "tsheet-netstandard-surface", isCollectible: true)
        {
            _explicitPaths = new Dictionary<string, string>(explicitPaths, StringComparer.Ordinal);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Only Tsheet.Core/Tsheet.Formula are isolated; everything else (netstandard.dll,
            // System.Private.CoreLib, ...) falls through to the default context's normal
            // resolution -- returning null here means "not mine, ask the default context."
            if (assemblyName.Name is not null && _explicitPaths.TryGetValue(assemblyName.Name, out string? path))
            {
                return LoadFromAssemblyPath(path);
            }
            return null;
        }
    }

    /// <summary>Loads the netstandard2.1 builds of Tsheet.Formula, Tsheet.Core, and Tsheet.Binding
    /// (dependency order) into one isolated <see cref="AssemblyLoadContext"/> and returns all three
    /// assemblies.</summary>
    public static (Assembly Formula, Assembly Core, Assembly Binding) LoadNetStandardAssemblies()
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Tsheet.Formula"] = NetStandardDllPath("Tsheet.Formula"),
            ["Tsheet.Core"] = NetStandardDllPath("Tsheet.Core"),
            ["Tsheet.Binding"] = NetStandardDllPath("Tsheet.Binding"),
        };
        var alc = new IsolatedLoadContext(paths);
        Assembly formula = alc.LoadFromAssemblyPath(paths["Tsheet.Formula"]);
        Assembly core = alc.LoadFromAssemblyPath(paths["Tsheet.Core"]);
        Assembly binding = alc.LoadFromAssemblyPath(paths["Tsheet.Binding"]);
        return (formula, core, binding);
    }

    /// <summary>The net10.0 builds, already loaded normally (this test project's own
    /// ProjectReferences) -- no isolation needed.</summary>
    public static (Assembly Formula, Assembly Core, Assembly Binding) Net10Assemblies() =>
        (typeof(Formula.FormulaFunctionAllowList).Assembly,
         typeof(Core.TsheetRow).Assembly,
         typeof(Binding.TsheetBinder).Assembly);

    /// <summary>Renders every public type and public member of <paramref name="assemblies"/> as
    /// one comparable line each: assembly-qualification stripped (so the polyfill
    /// IReadOnlySet&lt;T&gt; on netstandard2.1 and the real BCL one on net10.0 render identically
    /// -- the point of the comparison is API *shape*, not which assembly backs a shared BCL-named
    /// type), sorted so output order does not depend on reflection's (unspecified) member order.</summary>
    public static IReadOnlyList<string> Render(params Assembly[] assemblies)
    {
        var lines = new List<string>();
        foreach (Assembly asm in assemblies)
        {
            foreach (Type t in asm.GetExportedTypes())
            {
                // The public IReadOnlySet<T> polyfill (task015 A2) lives in the
                // System.Collections.Generic namespace, not Tsheet.*, and has to be public (a
                // public field's type cannot be less accessible than the field itself). On
                // net10.0 the real BCL declares that same-named/same-shaped interface, so it
                // never shows up as *this assembly's own* exported type there -- comparing "types
                // this assembly declares" would flag it as netstandard2.1-only even though a
                // consumer sees an identical, usable IReadOnlySet<T> either way. Namespace
                // filtering keeps the comparison to tsheet's own API, which is the thing task015
                // actually asks about.
                if (t.Namespace is null || !t.Namespace.StartsWith("Tsheet", StringComparison.Ordinal))
                {
                    continue;
                }
                lines.Add($"type {Fmt(t)}");
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (MemberInfo m in t.GetMembers(flags))
                {
                    string? line = FormatMember(t, m);
                    if (line is not null)
                    {
                        lines.Add(line);
                    }
                }
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static string? FormatMember(Type owner, MemberInfo m) => m switch
    {
        ConstructorInfo c => $"  {Fmt(owner)}.ctor({Params(c.GetParameters())})",
        MethodInfo mi when !mi.IsSpecialName =>
            $"  {Fmt(mi.ReturnType)} {Fmt(owner)}.{mi.Name}{GenericArgs(mi)}({Params(mi.GetParameters())})",
        PropertyInfo pi => $"  {Fmt(pi.PropertyType)} {Fmt(owner)}.{pi.Name} {{ {Accessors(pi)} }}",
        FieldInfo fi when !fi.IsSpecialName => $"  {(fi.IsInitOnly ? "readonly " : string.Empty)}{Fmt(fi.FieldType)} {Fmt(owner)}.{fi.Name}",
        EventInfo ei => $"  event {Fmt(ei.EventHandlerType!)} {Fmt(owner)}.{ei.Name}",
        _ => null, // property/event accessor methods (get_X etc., IsSpecialName) -- covered by the PropertyInfo/EventInfo case instead
    };

    private static string GenericArgs(MethodInfo mi) =>
        mi.IsGenericMethodDefinition ? $"<{string.Join(",", mi.GetGenericArguments().Select(g => g.Name))}>" : string.Empty;

    private static string Params(ParameterInfo[] ps) => string.Join(", ", ps.Select(p => Fmt(p.ParameterType)));

    private static string Accessors(PropertyInfo pi)
    {
        string result = string.Empty;
        if (pi.GetMethod is not null)
        {
            result += "get;";
        }
        if (pi.SetMethod is not null)
        {
            result += IsInit(pi.SetMethod) ? "init;" : "set;";
        }
        return result;
    }

    /// <summary>An init-only accessor's return parameter carries a required custom modifier named
    /// <c>System.Runtime.CompilerServices.IsExternalInit</c> -- checked by name, not by type
    /// identity, since the net10.0 build uses the real BCL type and the netstandard2.1 build uses
    /// this project's own polyfill (task015 A4): two different types with the same name, which is
    /// exactly the point of the comparison (shape, not assembly identity).</summary>
    private static bool IsInit(MethodInfo setMethod)
    {
        try
        {
            return setMethod.ReturnParameter.GetRequiredCustomModifiers()
                .Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit");
        }
        catch (Exception e) when (e is NotSupportedException or FileNotFoundException or FileLoadException)
        {
            // Best-effort: if a modifier can't be resolved across the isolated load context for
            // some reason, fall back to reporting a plain setter rather than failing the whole
            // surface dump over a get/init/set label.
            return false;
        }
    }

    private static string Fmt(Type t)
    {
        if (t.IsByRef)
        {
            return Fmt(t.GetElementType()!) + "&";
        }
        if (t.IsArray)
        {
            return Fmt(t.GetElementType()!) + "[]";
        }
        if (t.IsGenericParameter)
        {
            return t.Name;
        }
        if (t.IsGenericType)
        {
            Type def = t.GetGenericTypeDefinition();
            string name = StripArity(def.FullName ?? def.Name);
            string args = string.Join(",", t.GetGenericArguments().Select(Fmt));
            return $"{name}<{args}>";
        }
        if (t.IsNested && t.DeclaringType is not null)
        {
            return $"{Fmt(t.DeclaringType)}+{t.Name}";
        }
        return t.FullName ?? t.Name;
    }

    private static string StripArity(string name)
    {
        int tick = name.IndexOf('`');
        return tick < 0 ? name : name[..tick];
    }
}
