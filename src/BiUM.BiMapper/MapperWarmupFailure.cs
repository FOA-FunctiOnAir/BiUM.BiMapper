using System;

namespace BiUM.BiMapper;

public sealed record MapperWarmupFailure(Type SourceType, Type DestinationType, bool Projection, Exception Exception);