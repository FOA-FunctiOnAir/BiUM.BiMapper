using System;

namespace BiUM.BiMapper;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
public sealed class IgnoreMapAttribute : Attribute
{
}