#if !NET
// The C# 11 `required` member feature and C# 9 `init` accessors (both used by this project's
// internal parse-result types and public record types -- task015 A4) are pure compiler features:
// the compiler just needs these marker types to exist somewhere in the compilation. net10.0
// ships them in the real BCL; netstandard2.1's reference surface predates all of them, so the
// netstandard2.1 build declares its own copies here. They stay internal -- nothing outside this
// assembly needs to see them, only the compiler emitting/reading the modreq/attributes.
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
    internal sealed class RequiredMemberAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.All, AllowMultiple = true, Inherited = false)]
    internal sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string featureName)
        {
            FeatureName = featureName;
        }

        public string FeatureName { get; }
        public bool IsOptional { get; init; }

        public const string RefStructs = nameof(RefStructs);
        public const string RequiredMembers = nameof(RequiredMembers);
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
    internal sealed class SetsRequiredMembersAttribute : Attribute
    {
    }
}
#endif

namespace Tsheet.Core
{
    /// <summary>Null-argument guard usable from netstandard2.1, where
    /// <c>ArgumentNullException.ThrowIfNull</c> (.NET 6+) is outside the reference surface
    /// (task015 A3). Internal only -- every call site is inside this assembly.</summary>
    internal static class ArgumentGuard
    {
        public static void ThrowIfNull(object? value, string paramName)
        {
            if (value is null)
            {
                throw new ArgumentNullException(paramName);
            }
        }
    }
}
