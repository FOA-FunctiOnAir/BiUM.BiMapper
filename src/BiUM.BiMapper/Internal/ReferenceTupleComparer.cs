using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace BiUM.BiMapper.Internal;

internal sealed class ReferenceTupleComparer : IEqualityComparer<(object Source, Type DestinationType)>
{
    public static readonly ReferenceTupleComparer Instance = new();

    public bool Equals((object Source, Type DestinationType) x, (object Source, Type DestinationType) y)
    {
        return ReferenceEquals(x.Source, y.Source) && x.DestinationType == y.DestinationType;
    }

    public int GetHashCode((object Source, Type DestinationType) obj)
    {
        return HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Source), obj.DestinationType);
    }
}