using System.Collections.Immutable;
using FileCat.Core.Localization;

namespace FileCat.Core.Permissions;

internal sealed record PermissionChangeStage(PermissionDelta Change, PermissionSnapshot Expected, LocalizedText NativeCall);
internal sealed record PermissionChangePlan(PermissionSnapshot Expected, ImmutableArray<PermissionChangeStage> Stages, bool NeedsSetIdConsent);
