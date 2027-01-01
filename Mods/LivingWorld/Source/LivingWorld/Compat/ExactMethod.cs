using System;
using System.Reflection;

namespace LivingWorld;

/// <summary>Another mod's own method with exactly these parameters. An overload that takes a base type, an inherited or an open generic method means
/// that the mod has changed: null, and its adapter stays off.</summary>
internal static class ExactMethod
{
    internal static MethodInfo Find(Type type, string name, params Type[] signature)
    {
        MethodInfo method = type?.GetMethod(name, BindingFlags.Instance | BindingFlags.DeclaredOnly | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.ExactBinding, null, signature, null);
        return method?.ContainsGenericParameters == false ? method : null;
    }
}
