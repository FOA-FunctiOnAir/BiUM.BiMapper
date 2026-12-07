using System;

namespace BiUM.BiMapper;

public sealed class BiMapperException : Exception
{
    public BiMapperException(string message)
        : base(message)
    {
    }

    public BiMapperException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}