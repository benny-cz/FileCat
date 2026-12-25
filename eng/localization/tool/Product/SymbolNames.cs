using Microsoft.CodeAnalysis;

namespace FileCat.Localization.Tool;

/// <summary>The names that <c>positions.json</c> and the reports give to the product's members.</summary>
internal static class SymbolNames
{
    /// <summary>
    /// The full name, without type arguments: <c>System.String.StartsWith</c>, <c>FileCat.App.Views.PanelView.Row..ctor</c>.
    /// An extension method has the name of the class it is written in.
    /// </summary>
    public static string Full(ISymbol symbol)
    {
        string name = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } ? ".ctor" : symbol.Name;
        var inside = symbol.ContainingSymbol;
        return inside is null or INamespaceSymbol { IsGlobalNamespace: true } or IModuleSymbol or IAssemblySymbol ? name : $"{Full(inside)}.{name}";
    }

    /// <summary>The symbol is this type or one derived from it.</summary>
    public static bool IsA(ITypeSymbol? type, string baseType)
    {
        for (var at = type; at is not null; at = at.BaseType)
            if (at.Name == baseType[(baseType.LastIndexOf('.') + 1)..] && Full(at) == baseType) return true;
        return false;
    }

    public static bool IsException(ITypeSymbol? type) => IsA(type, "System.Exception");

    /// <summary>The symbol carries one of the marks of <c>FileCat.Core.Localization</c>, or an attribute of another library.</summary>
    public static bool IsMarked(ISymbol? symbol, string attribute) => symbol is not null && Has(symbol.GetAttributes(), attribute);

    /// <summary>
    /// The declaration carries the mark: the member's own, that of the member it overrides, or that of the record parameter
    /// which makes the property.
    /// </summary>
    public static bool IsDeclared(ISymbol? symbol, string attribute)
    {
        if (IsMarked(symbol, attribute)) return true;
        return symbol switch
        {
            IPropertySymbol { OverriddenProperty: { } overridden } => IsDeclared(overridden, attribute),
            IPropertySymbol { ContainingType.IsRecord: true } property =>
                property.ContainingType.InstanceConstructors.Any(c => c.Parameters.Any(p => p.Name == property.Name && IsMarked(p, attribute))),
            IMethodSymbol { OverriddenMethod: { } overridden } => IsDeclared(overridden, attribute),
            _ => false,
        };
    }

    public static bool Has(System.Collections.Immutable.ImmutableArray<AttributeData> attributes, string attribute)
    {
        foreach (var data in attributes)
            if (data.AttributeClass is { } type && type.Name == attribute[(attribute.LastIndexOf('.') + 1)..] && Full(type) == attribute) return true;
        return false;
    }
}
