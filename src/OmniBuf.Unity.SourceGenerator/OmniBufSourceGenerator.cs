using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace OmniBuf.Unity.SourceGenerator
{
    [Generator(LanguageNames.CSharp)]
    public sealed class OmniBufSourceGenerator : IIncrementalGenerator
    {
        private const string MessageAttrFullName = "OmniBuf.OmniBufMessageAttribute";
        private const string FieldAttrFullName = "OmniBuf.OmniBufFieldAttribute";

        private static readonly DiagnosticDescriptor MustBePartialDiagnostic = new DiagnosticDescriptor(
            id: "OBU001",
            title: "OmniBufMessage type must be partial",
            messageFormat: "Type '{0}' annotated with [OmniBufMessage] must be declared partial",
            category: "OmniBuf",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor InvalidFieldNumberDiagnostic = new DiagnosticDescriptor(
            id: "OBU002",
            title: "Invalid OmniBuf field number",
            messageFormat: "Member '{0}.{1}' has invalid OmniBuf field number {2} (must be 1..536870911)",
            category: "OmniBuf",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor DuplicateFieldNumberDiagnostic = new DiagnosticDescriptor(
            id: "OBU003",
            title: "Duplicate OmniBuf field number",
            messageFormat: "Type '{0}' declares duplicate OmniBuf field number {1} on '{2}'",
            category: "OmniBuf",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor UnsupportedMemberTypeDiagnostic = new DiagnosticDescriptor(
            id: "OBU004",
            title: "Unsupported OmniBuf field type",
            messageFormat: "Member '{0}.{1}' has unsupported OmniBuf field type '{2}'",
            category: "OmniBuf",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        private static readonly DiagnosticDescriptor GenericTypeNotSupportedDiagnostic = new DiagnosticDescriptor(
            id: "OBU005",
            title: "Generic OmniBufMessage types are not supported",
            messageFormat: "Type '{0}' cannot be generic when annotated with [OmniBufMessage]",
            category: "OmniBuf",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            IncrementalValuesProvider<MessageCandidate> candidates = context.SyntaxProvider
                .ForAttributeWithMetadataName(
                    MessageAttrFullName,
                    predicate: static (node, _) => node is TypeDeclarationSyntax,
                    transform: static (ctx, _) => ExtractMessage(ctx))
                .Where(static c => c is not null)!;

            context.RegisterSourceOutput(candidates, static (spc, candidate) =>
            {
                foreach (Diagnostic diag in candidate.Diagnostics)
                {
                    spc.ReportDiagnostic(diag);
                }

                if (candidate.Model is null)
                {
                    return;
                }

                string source = EmitMessageSource(candidate.Model);
                spc.AddSource(candidate.Model.HintName, SourceText.From(source, Encoding.UTF8));
            });
        }

        private static MessageCandidate? ExtractMessage(GeneratorAttributeSyntaxContext ctx)
        {
            if (ctx.TargetSymbol is not INamedTypeSymbol typeSymbol)
            {
                return null;
            }

            if (ctx.TargetNode is not TypeDeclarationSyntax typeDecl)
            {
                return null;
            }

            var diagnostics = new List<Diagnostic>();

            if (typeSymbol.TypeParameters.Length > 0)
            {
                diagnostics.Add(Diagnostic.Create(GenericTypeNotSupportedDiagnostic, typeDecl.Identifier.GetLocation(), typeSymbol.Name));
                return new MessageCandidate(null, diagnostics);
            }

            if (!IsDeclaredPartialWithContainers(typeDecl))
            {
                diagnostics.Add(Diagnostic.Create(MustBePartialDiagnostic, typeDecl.Identifier.GetLocation(), typeSymbol.Name));
                return new MessageCandidate(null, diagnostics);
            }

            AttributeData? msgAttr = ctx.Attributes.FirstOrDefault(
                a => a.AttributeClass?.ToDisplayString() == MessageAttrFullName);

            string schemaTypeName = typeSymbol.Name;
            bool generateOpaque = false;
            if (msgAttr is not null)
            {
                foreach (KeyValuePair<string, TypedConstant> kv in msgAttr.NamedArguments)
                {
                    if (kv.Key == "TypeName" && kv.Value.Value is string tn && !string.IsNullOrEmpty(tn))
                    {
                        schemaTypeName = tn;
                    }
                    else if (kv.Key == "GenerateOpaque" && kv.Value.Value is bool go)
                    {
                        generateOpaque = go;
                    }
                }
            }

            var fields = new List<FieldModel>();
            var seenFieldNumbers = new HashSet<uint>();

            foreach (ISymbol member in GetAllAnnotatedMembers(typeSymbol))
            {
                AttributeData? fieldAttr = member.GetAttributes().FirstOrDefault(
                    a => a.AttributeClass?.ToDisplayString() == FieldAttrFullName);
                if (fieldAttr is null)
                {
                    continue;
                }

                if (fieldAttr.ConstructorArguments.Length == 0 || fieldAttr.ConstructorArguments[0].Value is not uint fieldNum)
                {
                    continue;
                }

                Location loc = member.Locations.FirstOrDefault() ?? Location.None;
                if (fieldNum == 0 || fieldNum > 536_870_911u)
                {
                    diagnostics.Add(Diagnostic.Create(InvalidFieldNumberDiagnostic, loc, typeSymbol.Name, member.Name, fieldNum));
                    continue;
                }

                if (!seenFieldNumbers.Add(fieldNum))
                {
                    diagnostics.Add(Diagnostic.Create(DuplicateFieldNumberDiagnostic, loc, typeSymbol.Name, fieldNum, member.Name));
                    continue;
                }

                ITypeSymbol memberType;
                bool isProperty;
                if (member is IPropertySymbol prop)
                {
                    if (prop.IsStatic || prop.GetMethod is null || prop.SetMethod is null || prop.IsIndexer)
                    {
                        continue;
                    }

                    memberType = prop.Type;
                    isProperty = true;
                }
                else if (member is IFieldSymbol field)
                {
                    if (field.IsStatic || field.IsConst || field.IsReadOnly)
                    {
                        continue;
                    }

                    memberType = field.Type;
                    isProperty = false;
                }
                else
                {
                    continue;
                }

                string? explicitName = null;
                byte? explicitWire = null;
                byte? explicitKeyWire = null;
                byte? explicitValWire = null;
                bool omitEmpty = false;

                foreach (KeyValuePair<string, TypedConstant> kv in fieldAttr.NamedArguments)
                {
                    switch (kv.Key)
                    {
                        case "Name" when kv.Value.Value is string n && !string.IsNullOrEmpty(n):
                            explicitName = n;
                            break;
                        case "Wire" when kv.Value.Value is byte w:
                            explicitWire = w;
                            break;
                        case "KeyWire" when kv.Value.Value is byte kw:
                            explicitKeyWire = kw;
                            break;
                        case "ValueWire" when kv.Value.Value is byte vw:
                            explicitValWire = vw;
                            break;
                        case "OmitEmpty" when kv.Value.Value is bool oe:
                            omitEmpty = oe;
                            break;
                    }
                }

                string schemaName = explicitName ?? ToSnakeCase(member.Name);
                FieldModel? fm = BuildFieldModel(
                    member.Name,
                    isProperty,
                    memberType,
                    fieldNum,
                    schemaName,
                    explicitWire,
                    explicitKeyWire,
                    explicitValWire,
                    omitEmpty);

                if (fm is null)
                {
                    diagnostics.Add(Diagnostic.Create(
                        UnsupportedMemberTypeDiagnostic,
                        loc,
                        typeSymbol.Name,
                        member.Name,
                        memberType.ToDisplayString()));
                    continue;
                }

                fields.Add(fm);
            }

            fields.Sort(static (a, b) => a.FieldNumber.CompareTo(b.FieldNumber));

            bool isCyclic = DetectTypeCycle(typeSymbol);
            var containers = CollectContainingTypes(typeSymbol);

            string ns = typeSymbol.ContainingNamespace.IsGlobalNamespace
                ? string.Empty
                : typeSymbol.ContainingNamespace.ToDisplayString();

            string typeKeyword = GetTypeKeyword(typeDecl, typeSymbol);
            string fullTypeName = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string hintName = SanitizeHintName(typeSymbol.ToDisplayString()) + ".OmniBuf.g.cs";

            var model = new MessageModel(
                Namespace: ns,
                Containers: containers,
                Name: typeSymbol.Name,
                FullTypeName: fullTypeName,
                TypeKeyword: typeKeyword,
                IsValueType: typeSymbol.IsValueType,
                SchemaTypeName: schemaTypeName,
                GenerateOpaque: generateOpaque,
                IsCyclic: isCyclic,
                HintName: hintName,
                Fields: fields);

            return new MessageCandidate(model, diagnostics);
        }

        private static IEnumerable<ISymbol> GetAllAnnotatedMembers(INamedTypeSymbol typeSymbol)
        {
            var stack = new Stack<INamedTypeSymbol>();
            for (INamedTypeSymbol? cur = typeSymbol; cur is not null && cur.SpecialType != SpecialType.System_Object; cur = cur.BaseType)
            {
                stack.Push(cur);
            }

            while (stack.Count > 0)
            {
                INamedTypeSymbol t = stack.Pop();
                foreach (ISymbol m in t.GetMembers())
                {
                    if (m is IPropertySymbol or IFieldSymbol)
                    {
                        yield return m;
                    }
                }
            }
        }

        private static bool IsDeclaredPartialWithContainers(TypeDeclarationSyntax decl)
        {
            SyntaxNode? cur = decl;
            while (cur is TypeDeclarationSyntax td)
            {
                if (!td.Modifiers.Any(static m => m.IsKind(SyntaxKind.PartialKeyword)))
                {
                    return false;
                }

                cur = td.Parent;
            }

            return true;
        }

        private static List<ContainerTypeInfo> CollectContainingTypes(INamedTypeSymbol typeSymbol)
        {
            var list = new List<ContainerTypeInfo>();
            for (INamedTypeSymbol? cur = typeSymbol.ContainingType; cur is not null; cur = cur.ContainingType)
            {
                string kw = cur.IsRecord
                    ? (cur.IsValueType ? "record struct" : "record")
                    : (cur.IsValueType ? "struct" : "class");
                list.Add(new ContainerTypeInfo(cur.Name, kw));
            }

            list.Reverse();
            return list;
        }

        private static string GetTypeKeyword(TypeDeclarationSyntax decl, INamedTypeSymbol sym)
        {
            if (decl is RecordDeclarationSyntax)
            {
                return sym.IsValueType ? "record struct" : "record";
            }

            return sym.IsValueType ? "struct" : "class";
        }

        private static bool DetectTypeCycle(INamedTypeSymbol root)
        {
            var visiting = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            return HasCycleDfs(root, visiting, visited);
        }

        private static bool HasCycleDfs(
            INamedTypeSymbol current,
            HashSet<ISymbol> visiting,
            HashSet<ISymbol> visited)
        {
            if (visiting.Contains(current))
            {
                return true;
            }

            if (visited.Contains(current))
            {
                return false;
            }

            visiting.Add(current);
            foreach (ISymbol m in GetAllAnnotatedMembers(current))
            {
                if (!m.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == FieldAttrFullName))
                {
                    continue;
                }

                ITypeSymbol? mt = m switch
                {
                    IPropertySymbol p => p.Type,
                    IFieldSymbol f => f.Type,
                    _ => null,
                };

                if (mt is null)
                {
                    continue;
                }

                INamedTypeSymbol? sub = ExtractReferencedMessageType(mt);
                if (sub is not null && HasCycleDfs(sub, visiting, visited))
                {
                    return true;
                }
            }

            visiting.Remove(current);
            visited.Add(current);
            return false;
        }

        private static INamedTypeSymbol? ExtractReferencedMessageType(ITypeSymbol type)
        {
            if (type is IArrayTypeSymbol arr)
            {
                return ExtractReferencedMessageType(arr.ElementType);
            }

            if (type is INamedTypeSymbol named)
            {
                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && named.TypeArguments.Length == 1)
                {
                    return ExtractReferencedMessageType(named.TypeArguments[0]);
                }

                string orig = named.OriginalDefinition.ToDisplayString();
                if (orig == "System.Collections.Generic.List<T>" && named.TypeArguments.Length == 1)
                {
                    return ExtractReferencedMessageType(named.TypeArguments[0]);
                }

                if (orig == "System.Collections.Generic.Dictionary<TKey, TValue>" && named.TypeArguments.Length == 2)
                {
                    return ExtractReferencedMessageType(named.TypeArguments[1]);
                }

                if (IsOmniBufMessageType(named))
                {
                    return named;
                }
            }

            return null;
        }

        private static bool IsOmniBufMessageType(ITypeSymbol type)
        {
            return type is INamedTypeSymbol named
                && named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == MessageAttrFullName);
        }

        private static UnityMathKind GetUnityMathKind(ITypeSymbol type)
        {
            if (type is not INamedTypeSymbol named || !named.IsValueType)
            {
                return UnityMathKind.None;
            }

            string ns = named.ContainingNamespace.IsGlobalNamespace
                ? string.Empty
                : named.ContainingNamespace.ToDisplayString();

            if (ns != "UnityEngine" && ns != "OmniBuf.Unity.Math")
            {
                return UnityMathKind.None;
            }

            return named.Name switch
            {
                "Vector2" => UnityMathKind.Vector2,
                "Vector3" => UnityMathKind.Vector3,
                "Vector4" => UnityMathKind.Vector4,
                "Quaternion" => UnityMathKind.Quaternion,
                "Color" => UnityMathKind.Color,
                "Color32" => UnityMathKind.Color32,
                "Bounds" => UnityMathKind.Bounds,
                "Rect" => UnityMathKind.Rect,
                _ => UnityMathKind.None,
            };
        }

        private static FieldModel? BuildFieldModel(
            string memberName,
            bool isProperty,
            ITypeSymbol memberType,
            uint fieldNum,
            string schemaName,
            byte? explicitWire,
            byte? explicitKeyWire,
            byte? explicitValWire,
            bool omitEmpty)
        {
            // Check Nullable<T> first
            if (memberType is INamedTypeSymbol nt
                && nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && nt.TypeArguments.Length == 1)
            {
                ITypeSymbol inner = nt.TypeArguments[0];
                if (TryClassifyScalar(inner, explicitWire, out ScalarKind sk, out byte wt, out string? enumTypeName, out string? enumUnderlying))
                {
                    return new FieldModel(
                        MemberName: memberName,
                        IsProperty: isProperty,
                        FieldNumber: fieldNum,
                        SchemaName: schemaName,
                        Category: FieldCategory.NullableScalar,
                        TypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        InnerTypeDisplay: inner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        WireType: wt,
                        Scalar: sk,
                        EnumTypeName: enumTypeName,
                        EnumUnderlyingTypeName: enumUnderlying,
                        OmitEmpty: omitEmpty);
                }

                UnityMathKind nMath = GetUnityMathKind(inner);
                if (nMath != UnityMathKind.None)
                {
                    return new FieldModel(
                        MemberName: memberName,
                        IsProperty: isProperty,
                        FieldNumber: fieldNum,
                        SchemaName: schemaName,
                        Category: FieldCategory.UnityMath,
                        TypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        InnerTypeDisplay: inner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        WireType: 12,
                        IsNullable: true,
                        UnityMath: nMath,
                        OmitEmpty: omitEmpty);
                }

                if (IsOmniBufMessageType(inner))
                {
                    return new FieldModel(
                        MemberName: memberName,
                        IsProperty: isProperty,
                        FieldNumber: fieldNum,
                        SchemaName: schemaName,
                        Category: FieldCategory.SubMsg,
                        TypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        InnerTypeDisplay: inner.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        WireType: 12,
                        IsNullable: true,
                        SubMsgIsValueType: true,
                        SubMsgIsCyclic: DetectTypeCycle((INamedTypeSymbol)inner),
                        OmitEmpty: omitEmpty);
                }

                return null;
            }

            // byte[] is WireBytes (not WireArray<byte>)
            if (memberType is IArrayTypeSymbol byteArr && byteArr.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Scalar,
                    TypeDisplay: "byte[]",
                    InnerTypeDisplay: "byte[]",
                    WireType: 11,
                    Scalar: ScalarKind.Bytes,
                    OmitEmpty: omitEmpty);
            }

            // Scalar or Enum
            if (TryClassifyScalar(memberType, explicitWire, out ScalarKind scalarKind, out byte wireType, out string? enumName, out string? enumUnder))
            {
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Scalar,
                    TypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    InnerTypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    WireType: wireType,
                    Scalar: scalarKind,
                    EnumTypeName: enumName,
                    EnumUnderlyingTypeName: enumUnder,
                    OmitEmpty: omitEmpty);
            }

            // Unity math struct
            UnityMathKind mathKind = GetUnityMathKind(memberType);
            if (mathKind != UnityMathKind.None)
            {
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.UnityMath,
                    TypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    InnerTypeDisplay: memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    WireType: 12,
                    IsNullable: false,
                    UnityMath: mathKind,
                    OmitEmpty: omitEmpty);
            }

            // Nested [OmniBufMessage]
            if (IsOmniBufMessageType(memberType))
            {
                var subNamed = (INamedTypeSymbol)memberType;
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.SubMsg,
                    TypeDisplay: subNamed.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    InnerTypeDisplay: subNamed.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    WireType: 12,
                    IsNullable: !subNamed.IsValueType,
                    SubMsgIsValueType: subNamed.IsValueType,
                    SubMsgIsCyclic: DetectTypeCycle(subNamed),
                    SubMsgOpaqueNestedStrings: CollectSubMsgStringFields(subNamed),
                    OmitEmpty: omitEmpty);
            }

            // Array T[]
            if (memberType is IArrayTypeSymbol arrSym)
            {
                return BuildSequenceFieldModel(
                    memberName,
                    isProperty,
                    fieldNum,
                    schemaName,
                    FieldCategory.Array,
                    arrSym.ElementType,
                    explicitValWire,
                    omitEmpty);
            }

            // List<T> or Dictionary<TKey, TVal>
            if (memberType is INamedTypeSymbol generic)
            {
                string origDef = generic.OriginalDefinition.ToDisplayString();
                if (origDef == "System.Collections.Generic.List<T>" && generic.TypeArguments.Length == 1)
                {
                    return BuildSequenceFieldModel(
                        memberName,
                        isProperty,
                        fieldNum,
                        schemaName,
                        FieldCategory.List,
                        generic.TypeArguments[0],
                        explicitValWire,
                        omitEmpty);
                }

                if (origDef == "System.Collections.Generic.Dictionary<TKey, TValue>" && generic.TypeArguments.Length == 2)
                {
                    return BuildMapFieldModel(
                        memberName,
                        isProperty,
                        fieldNum,
                        schemaName,
                        generic.TypeArguments[0],
                        generic.TypeArguments[1],
                        explicitKeyWire,
                        explicitValWire,
                        omitEmpty);
                }
            }

            return null;
        }

        private static List<(string MemberName, uint FieldNum)> CollectSubMsgStringFields(INamedTypeSymbol subType)
        {
            var result = new List<(string, uint)>();
            foreach (ISymbol m in GetAllAnnotatedMembers(subType))
            {
                AttributeData? fa = m.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == FieldAttrFullName);
                if (fa is null || fa.ConstructorArguments.Length == 0 || fa.ConstructorArguments[0].Value is not uint fn)
                {
                    continue;
                }

                ITypeSymbol? mt = m switch
                {
                    IPropertySymbol p => p.Type,
                    IFieldSymbol f => f.Type,
                    _ => null,
                };

                if (mt?.SpecialType == SpecialType.System_String)
                {
                    result.Add((m.Name, fn));
                }
            }

            result.Sort(static (a, b) => a.Item2.CompareTo(b.Item2));
            return result;
        }

        private static FieldModel? BuildSequenceFieldModel(
            string memberName,
            bool isProperty,
            uint fieldNum,
            string schemaName,
            FieldCategory category,
            ITypeSymbol elemType,
            byte? explicitElemWire,
            bool omitEmpty)
        {
            if (elemType is IArrayTypeSymbol bArr && bArr.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: category,
                    TypeDisplay: category == FieldCategory.List ? "global::System.Collections.Generic.List<byte[]>" : "byte[][]",
                    InnerTypeDisplay: "byte[]",
                    WireType: 13,
                    ElemWireType: 11,
                    ElemScalar: ScalarKind.Bytes,
                    OmitEmpty: omitEmpty);
            }

            if (TryClassifyScalar(elemType, explicitElemWire, out ScalarKind sk, out byte elemWt, out string? enumName, out string? enumUnder))
            {
                if (elemWt == 3)
                {
                    elemWt = 2; // Canonical BoolFalse element type
                }

                string elemDisplay = elemType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: category,
                    TypeDisplay: category == FieldCategory.List
                        ? $"global::System.Collections.Generic.List<{elemDisplay}>"
                        : $"{elemDisplay}[]",
                    InnerTypeDisplay: elemDisplay,
                    WireType: 13,
                    ElemWireType: elemWt,
                    ElemScalar: sk,
                    ElemEnumTypeName: enumName,
                    ElemEnumUnderlyingTypeName: enumUnder,
                    OmitEmpty: omitEmpty);
            }

            UnityMathKind elemMath = GetUnityMathKind(elemType);
            if (elemMath != UnityMathKind.None)
            {
                string elemDisplay = elemType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: category,
                    TypeDisplay: category == FieldCategory.List
                        ? $"global::System.Collections.Generic.List<{elemDisplay}>"
                        : $"{elemDisplay}[]",
                    InnerTypeDisplay: elemDisplay,
                    WireType: 13,
                    ElemWireType: 12,
                    ElemUnityMath: elemMath,
                    OmitEmpty: omitEmpty);
            }

            if (IsOmniBufMessageType(elemType))
            {
                var subNamed = (INamedTypeSymbol)elemType;
                string elemDisplay = subNamed.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: category,
                    TypeDisplay: category == FieldCategory.List
                        ? $"global::System.Collections.Generic.List<{elemDisplay}>"
                        : $"{elemDisplay}[]",
                    InnerTypeDisplay: elemDisplay,
                    WireType: 13,
                    ElemWireType: 12,
                    ElemIsSubMsg: true,
                    SubMsgIsValueType: subNamed.IsValueType,
                    SubMsgIsCyclic: DetectTypeCycle(subNamed),
                    OmitEmpty: omitEmpty);
            }

            return null;
        }

        private static FieldModel? BuildMapFieldModel(
            string memberName,
            bool isProperty,
            uint fieldNum,
            string schemaName,
            ITypeSymbol keyType,
            ITypeSymbol valType,
            byte? explicitKeyWire,
            byte? explicitValWire,
            bool omitEmpty)
        {
            if (!TryClassifyScalar(keyType, explicitKeyWire, out ScalarKind keyScalar, out byte keyWt, out string? keyEnumName, out string? keyEnumUnder))
            {
                return null;
            }

            if (keyWt == 3)
            {
                keyWt = 2;
            }

            if (keyWt is not (0 or 1 or 2 or 4 or 5 or 6 or 7 or 10))
            {
                return null;
            }

            string keyDisplay = keyType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            if (valType is IArrayTypeSymbol bArr && bArr.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Map,
                    TypeDisplay: $"global::System.Collections.Generic.Dictionary<{keyDisplay}, byte[]>",
                    InnerTypeDisplay: "byte[]",
                    WireType: 14,
                    MapKeyTypeDisplay: keyDisplay,
                    MapKeyWireType: keyWt,
                    MapKeyScalar: keyScalar,
                    MapKeyEnumTypeName: keyEnumName,
                    MapKeyEnumUnderlyingTypeName: keyEnumUnder,
                    ElemWireType: 11,
                    ElemScalar: ScalarKind.Bytes,
                    OmitEmpty: omitEmpty);
            }

            if (TryClassifyScalar(valType, explicitValWire, out ScalarKind valScalar, out byte valWt, out string? valEnumName, out string? valEnumUnder))
            {
                if (valWt == 3)
                {
                    valWt = 2;
                }

                string valDisplay = valType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Map,
                    TypeDisplay: $"global::System.Collections.Generic.Dictionary<{keyDisplay}, {valDisplay}>",
                    InnerTypeDisplay: valDisplay,
                    WireType: 14,
                    MapKeyTypeDisplay: keyDisplay,
                    MapKeyWireType: keyWt,
                    MapKeyScalar: keyScalar,
                    MapKeyEnumTypeName: keyEnumName,
                    MapKeyEnumUnderlyingTypeName: keyEnumUnder,
                    ElemWireType: valWt,
                    ElemScalar: valScalar,
                    ElemEnumTypeName: valEnumName,
                    ElemEnumUnderlyingTypeName: valEnumUnder,
                    OmitEmpty: omitEmpty);
            }

            UnityMathKind valMath = GetUnityMathKind(valType);
            if (valMath != UnityMathKind.None)
            {
                string valDisplay = valType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Map,
                    TypeDisplay: $"global::System.Collections.Generic.Dictionary<{keyDisplay}, {valDisplay}>",
                    InnerTypeDisplay: valDisplay,
                    WireType: 14,
                    MapKeyTypeDisplay: keyDisplay,
                    MapKeyWireType: keyWt,
                    MapKeyScalar: keyScalar,
                    MapKeyEnumTypeName: keyEnumName,
                    MapKeyEnumUnderlyingTypeName: keyEnumUnder,
                    ElemWireType: 12,
                    ElemUnityMath: valMath,
                    OmitEmpty: omitEmpty);
            }

            if (IsOmniBufMessageType(valType))
            {
                var subNamed = (INamedTypeSymbol)valType;
                string valDisplay = subNamed.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return new FieldModel(
                    MemberName: memberName,
                    IsProperty: isProperty,
                    FieldNumber: fieldNum,
                    SchemaName: schemaName,
                    Category: FieldCategory.Map,
                    TypeDisplay: $"global::System.Collections.Generic.Dictionary<{keyDisplay}, {valDisplay}>",
                    InnerTypeDisplay: valDisplay,
                    WireType: 14,
                    MapKeyTypeDisplay: keyDisplay,
                    MapKeyWireType: keyWt,
                    MapKeyScalar: keyScalar,
                    MapKeyEnumTypeName: keyEnumName,
                    MapKeyEnumUnderlyingTypeName: keyEnumUnder,
                    ElemWireType: 12,
                    ElemIsSubMsg: true,
                    SubMsgIsValueType: subNamed.IsValueType,
                    SubMsgIsCyclic: DetectTypeCycle(subNamed),
                    OmitEmpty: omitEmpty);
            }

            return null;
        }

        private static bool TryClassifyScalar(
            ITypeSymbol type,
            byte? explicitWire,
            out ScalarKind scalarKind,
            out byte wireType,
            out string? enumTypeName,
            out string? enumUnderlyingTypeName)
        {
            enumTypeName = null;
            enumUnderlyingTypeName = null;
            ITypeSymbol target = type;

            if (type is INamedTypeSymbol enumSym && enumSym.TypeKind == TypeKind.Enum && enumSym.EnumUnderlyingType is not null)
            {
                enumTypeName = enumSym.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                target = enumSym.EnumUnderlyingType;
                enumUnderlyingTypeName = target.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            }

            switch (target.SpecialType)
            {
                case SpecialType.System_Boolean:
                    scalarKind = ScalarKind.Bool;
                    wireType = 2; // BoolFalse/BoolTrue
                    return true;
                case SpecialType.System_Byte:
                    scalarKind = ScalarKind.Byte;
                    wireType = explicitWire ?? 0;
                    return true;
                case SpecialType.System_UInt16:
                    scalarKind = ScalarKind.UInt16;
                    wireType = explicitWire ?? 0;
                    return true;
                case SpecialType.System_UInt32:
                    scalarKind = ScalarKind.UInt32;
                    wireType = explicitWire ?? 0;
                    return true;
                case SpecialType.System_UInt64:
                    scalarKind = ScalarKind.UInt64;
                    wireType = explicitWire ?? 0;
                    return true;
                case SpecialType.System_SByte:
                    scalarKind = ScalarKind.SByte;
                    wireType = explicitWire ?? 1;
                    return true;
                case SpecialType.System_Int16:
                    scalarKind = ScalarKind.Int16;
                    wireType = explicitWire ?? 1;
                    return true;
                case SpecialType.System_Int32:
                    scalarKind = ScalarKind.Int32;
                    wireType = explicitWire ?? 1;
                    return true;
                case SpecialType.System_Int64:
                    scalarKind = ScalarKind.Int64;
                    wireType = explicitWire ?? 1;
                    return true;
                case SpecialType.System_Single:
                    scalarKind = ScalarKind.Float32;
                    wireType = 8;
                    return true;
                case SpecialType.System_Double:
                    scalarKind = ScalarKind.Float64;
                    wireType = 9;
                    return true;
                case SpecialType.System_String:
                    scalarKind = ScalarKind.String;
                    wireType = 10;
                    return true;
                default:
                    scalarKind = ScalarKind.None;
                    wireType = 0;
                    return false;
            }
        }

        private static string EmitMessageSource(MessageModel m)
        {
            var sb = new StringBuilder(8192);
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable enable");
            sb.AppendLine();

            string indent = "";
            if (!string.IsNullOrEmpty(m.Namespace))
            {
                sb.AppendLine($"namespace {m.Namespace}");
                sb.AppendLine("{");
                indent = "    ";
            }

            foreach (ContainerTypeInfo c in m.Containers)
            {
                sb.AppendLine($"{indent}partial {c.Keyword} {c.Name}");
                sb.AppendLine($"{indent}{{");
                indent += "    ";
            }

            sb.AppendLine($"{indent}partial {m.TypeKeyword} {m.Name} : global::OmniBuf.IOmniBufMessage");
            sb.AppendLine($"{indent}{{");

            string bi = indent + "    ";
            EmitMarshalMethods(sb, m, bi);
            EmitUnmarshalMethods(sb, m, bi);
            EmitSchemaMetaMethods(sb, m, bi);

            sb.AppendLine($"{indent}}}");

            if (m.GenerateOpaque && m.Containers.Count == 0)
            {
                sb.AppendLine();
                EmitOpaqueViewClass(sb, m, indent);
            }

            for (int i = m.Containers.Count - 1; i >= 0; i--)
            {
                indent = indent.Substring(0, indent.Length - 4);
                sb.AppendLine($"{indent}}}");
            }

            if (!string.IsNullOrEmpty(m.Namespace))
            {
                sb.AppendLine("}");
            }

            return sb.ToString();
        }

        private static void EmitMarshalMethods(StringBuilder sb, MessageModel m, string ind)
        {
            string t = m.FullTypeName;

            sb.AppendLine($"{ind}public byte[] MarshalOmniBuf(global::OmniBuf.MarshalOptions options = default) => MarshalOmniBuf(this, options);");
            sb.AppendLine();
            sb.AppendLine($"{ind}public void MarshalOmniBuf(global::OmniBuf.OmniBufEncoder encoder, global::OmniBuf.MarshalOptions options = default) => MarshalOmniBuf(encoder, this, options);");
            sb.AppendLine();
            sb.AppendLine($"{ind}public static byte[] MarshalOmniBuf({t} value, global::OmniBuf.MarshalOptions options = default)");
            sb.AppendLine($"{ind}{{");
            if (!m.IsValueType)
            {
                sb.AppendLine($"{ind}    if (value is null) throw new global::System.ArgumentNullException(nameof(value));");
            }

            sb.AppendLine($"{ind}    global::OmniBuf.OmniBufEncoder encoder = global::OmniBuf.OmniBufEncoder.RentThreadLocal(out bool rented);");
            sb.AppendLine($"{ind}    try");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        MarshalOmniBuf(encoder, value, options);");
            sb.AppendLine($"{ind}        return encoder.ToArray();");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    finally");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        global::OmniBuf.OmniBufEncoder.ReturnThreadLocal(encoder, rented);");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();

            sb.AppendLine($"{ind}public static void MarshalOmniBuf(global::OmniBuf.OmniBufEncoder encoder, {t} value, global::OmniBuf.MarshalOptions options = default)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (encoder is null) throw new global::System.ArgumentNullException(nameof(encoder));");
            if (!m.IsValueType)
            {
                sb.AppendLine($"{ind}    if (value is null) throw new global::System.ArgumentNullException(nameof(value));");
            }

            sb.AppendLine($"{ind}    if (options.SelfDescribing)");
            sb.AppendLine($"{ind}    {{");
            if (m.IsCyclic)
            {
                sb.AppendLine($"{ind}        global::OmniBuf.SchemaMeta? meta = BuildOmniBufValueSchemaMeta(value, 1, null);");
            }
            else
            {
                sb.AppendLine($"{ind}        global::OmniBuf.SchemaMeta? meta = BuildOmniBufSchemaMeta(1);");
            }

            sb.AppendLine($"{ind}        if (meta is not null)");
            sb.AppendLine($"{ind}        {{");
            sb.AppendLine($"{ind}            global::OmniBuf.SchemaMeta.WriteField0(encoder, meta, options.Deterministic);");
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    EncodeOmniBufFields(encoder, value, options.Deterministic, 0);");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();

            sb.AppendLine($"{ind}internal static void EncodeOmniBufFields(global::OmniBuf.OmniBufEncoder encoder, {t} value, bool deterministic, int depth)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (depth > global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        global::OmniBuf.OmniBufEncoder.ThrowMaxDepthExceeded(depth);");
            sb.AppendLine($"{ind}    }}");

            foreach (FieldModel f in m.Fields)
            {
                EmitFieldEncode(sb, f, "value." + f.MemberName, ind + "    ");
            }

            sb.AppendLine($"{ind}}}");
            sb.AppendLine();

            EmitSizeHintMethod(sb, m, ind);
        }

        private static void EmitSizeHintMethod(StringBuilder sb, MessageModel m, string ind)
        {
            string t = m.FullTypeName;
            sb.AppendLine($"{ind}[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            sb.AppendLine($"{ind}internal static int EstimateOmniBufSizeHint({t} value)");
            sb.AppendLine($"{ind}{{");
            if (!m.IsValueType)
            {
                sb.AppendLine($"{ind}    if (value is null) return 0;");
            }

            int fixedBase = 0;
            var dynamicTerms = new List<string>();
            foreach (FieldModel f in m.Fields)
            {
                switch (f.Category)
                {
                    case FieldCategory.Scalar:
                        if (f.Scalar == ScalarKind.String)
                        {
                            fixedBase += 3;
                            dynamicTerms.Add($"(value.{f.MemberName} is null ? 0 : value.{f.MemberName}.Length)");
                        }
                        else if (f.Scalar == ScalarKind.Bytes)
                        {
                            fixedBase += 3;
                            dynamicTerms.Add($"(value.{f.MemberName} is null ? 0 : value.{f.MemberName}.Length)");
                        }
                        else
                        {
                            fixedBase += f.WireType is 5 or 7 or 9 ? 10 : (f.WireType is 4 or 6 or 8 ? 6 : 4);
                        }

                        break;
                    case FieldCategory.SubMsg when !m.IsCyclic && !f.SubMsgIsCyclic:
                        fixedBase += 4;
                        if (f.IsNullable && f.SubMsgIsValueType)
                        {
                            dynamicTerms.Add($"(value.{f.MemberName}.HasValue ? {f.InnerTypeDisplay}.EstimateOmniBufSizeHint(value.{f.MemberName}.Value) : 0)");
                        }
                        else
                        {
                            dynamicTerms.Add($"{f.InnerTypeDisplay}.EstimateOmniBufSizeHint(value.{f.MemberName}!)");
                        }

                        break;
                    default:
                        fixedBase += 8;
                        break;
                }
            }

            if (dynamicTerms.Count == 0)
            {
                sb.AppendLine($"{ind}    return {fixedBase};");
            }
            else
            {
                sb.AppendLine($"{ind}    return {fixedBase} + {string.Join(" + ", dynamicTerms)};");
            }

            sb.AppendLine($"{ind}}}");
            sb.AppendLine();
        }

        private static void EmitFieldEncode(StringBuilder sb, FieldModel f, string access, string ind)
        {
            string fnum = f.FieldNumber.ToString(CultureInfo.InvariantCulture) + "u";
            switch (f.Category)
            {
                case FieldCategory.Scalar:
                    EmitScalarFieldEncode(sb, f, access, fnum, ind);
                    break;

                case FieldCategory.NullableScalar:
                    sb.AppendLine($"{ind}if ({access}.HasValue)");
                    sb.AppendLine($"{ind}{{");
                    sb.AppendLine($"{ind}    var __nv_{f.FieldNumber} = {access}.Value;");
                    EmitScalarFieldEncode(sb, f, $"__nv_{f.FieldNumber}", fnum, ind + "    ", forceNoOmit: true);
                    sb.AppendLine($"{ind}}}");
                    break;

                case FieldCategory.UnityMath:
                    if (f.IsNullable)
                    {
                        sb.AppendLine($"{ind}if ({access}.HasValue)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.Unity.OmniBufUnityMath.Write{f.UnityMath}Field(encoder, {fnum}, {access}.Value);");
                        sb.AppendLine($"{ind}}}");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}global::OmniBuf.Unity.OmniBufUnityMath.Write{f.UnityMath}Field(encoder, {fnum}, {access});");
                    }

                    break;

                case FieldCategory.SubMsg:
                    if (f.IsNullable)
                    {
                        if (f.SubMsgIsValueType)
                        {
                            sb.AppendLine($"{ind}if ({access}.HasValue)");
                            sb.AppendLine($"{ind}{{");
                            EmitBeginSubMsgTag(sb, f.FieldNumber, $"{f.InnerTypeDisplay}.EstimateOmniBufSizeHint({access}.Value)", ind + "    ");
                            sb.AppendLine($"{ind}    {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, {access}.Value, deterministic, depth + 1);");
                            sb.AppendLine($"{ind}    encoder.EndSubMsg();");
                            sb.AppendLine($"{ind}}}");
                        }
                        else
                        {
                            sb.AppendLine($"{ind}if ({access} is {{ }} __sub_{f.FieldNumber})");
                            sb.AppendLine($"{ind}{{");
                            EmitBeginSubMsgTag(sb, f.FieldNumber, $"{f.InnerTypeDisplay}.EstimateOmniBufSizeHint(__sub_{f.FieldNumber})", ind + "    ");
                            sb.AppendLine($"{ind}    {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, __sub_{f.FieldNumber}, deterministic, depth + 1);");
                            sb.AppendLine($"{ind}    encoder.EndSubMsg();");
                            sb.AppendLine($"{ind}}}");
                        }
                    }
                    else
                    {
                        EmitBeginSubMsgTag(sb, f.FieldNumber, $"{f.InnerTypeDisplay}.EstimateOmniBufSizeHint({access})", ind);
                        sb.AppendLine($"{ind}{f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, {access}, deterministic, depth + 1);");
                        sb.AppendLine($"{ind}encoder.EndSubMsg();");
                    }

                    break;

                case FieldCategory.List:
                case FieldCategory.Array:
                    {
                        string countProp = f.Category == FieldCategory.List ? "Count" : "Length";
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    var __seq_{f.FieldNumber} = {access};");
                        sb.AppendLine($"{ind}    int __cnt_{f.FieldNumber} = __seq_{f.FieldNumber} is null ? 0 : __seq_{f.FieldNumber}.{countProp};");
                        if (f.OmitEmpty)
                        {
                            sb.AppendLine($"{ind}    if (__cnt_{f.FieldNumber} > 0)");
                            sb.AppendLine($"{ind}    {{");
                            EmitSequenceEncodeBody(sb, f, $"__seq_{f.FieldNumber}", $"__cnt_{f.FieldNumber}", ind + "        ");
                            sb.AppendLine($"{ind}    }}");
                        }
                        else
                        {
                            sb.AppendLine($"{ind}    if (__cnt_{f.FieldNumber} > 0 || depth + 1 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                            sb.AppendLine($"{ind}    {{");
                            EmitSequenceEncodeBody(sb, f, $"__seq_{f.FieldNumber}", $"__cnt_{f.FieldNumber}", ind + "        ");
                            sb.AppendLine($"{ind}    }}");
                        }

                        sb.AppendLine($"{ind}}}");
                        break;
                    }

                case FieldCategory.Map:
                    {
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    var __map_{f.FieldNumber} = {access};");
                        sb.AppendLine($"{ind}    int __mcnt_{f.FieldNumber} = __map_{f.FieldNumber} is null ? 0 : __map_{f.FieldNumber}.Count;");
                        if (f.OmitEmpty)
                        {
                            sb.AppendLine($"{ind}    if (__mcnt_{f.FieldNumber} > 0)");
                            sb.AppendLine($"{ind}    {{");
                            EmitMapEncodeBody(sb, f, $"__map_{f.FieldNumber}", $"__mcnt_{f.FieldNumber}", ind + "        ");
                            sb.AppendLine($"{ind}    }}");
                        }
                        else
                        {
                            sb.AppendLine($"{ind}    if (__mcnt_{f.FieldNumber} > 0 || depth + 1 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                            sb.AppendLine($"{ind}    {{");
                            EmitMapEncodeBody(sb, f, $"__map_{f.FieldNumber}", $"__mcnt_{f.FieldNumber}", ind + "        ");
                            sb.AppendLine($"{ind}    }}");
                        }

                        sb.AppendLine($"{ind}}}");
                        break;
                    }
            }
        }

        private static void EmitSequenceEncodeBody(StringBuilder sb, FieldModel f, string seqVar, string cntVar, string ind)
        {
            string elemWtEnum = WireTypeEnumName(f.ElemWireType);
            sb.AppendLine($"{ind}if (depth + 1 > global::OmniBuf.OmniBufConstants.MaxNestingDepth) global::OmniBuf.OmniBufEncoder.ThrowMaxDepthExceeded(depth + 1);");

            ulong rawArrTag = ((ulong)f.FieldNumber << 4) | 13UL;
            bool isTag1 = rawArrTag <= 127UL;
            bool isTag2 = !isTag1 && rawArrTag <= 16_383UL;

            if (f.Category == FieldCategory.List && isTag1 && f.ElemEnumTypeName is null)
            {
                byte t1 = (byte)((rawArrTag << 1) | 1UL);
                if (f.ElemScalar == ScalarKind.String)
                {
                    sb.AppendLine($"{ind}encoder.WriteStringListFieldTag1(0x{t1:X2}, {seqVar});");
                    return;
                }

                if (f.ElemScalar == ScalarKind.UInt32 && f.ElemWireType == 0)
                {
                    sb.AppendLine($"{ind}encoder.WriteUint32ListFieldTag1(0x{t1:X2}, {seqVar});");
                    return;
                }
            }

            if (f.ElemIsSubMsg)
            {
                sb.AppendLine($"{ind}int __arrHint = 4;");
                sb.AppendLine($"{ind}if ({seqVar} is not null)");
                sb.AppendLine($"{ind}{{");
                sb.AppendLine($"{ind}    for (int __hi = 0; __hi < {cntVar}; __hi++)");
                sb.AppendLine($"{ind}    {{");
                sb.AppendLine($"{ind}        __arrHint += 4 + {f.InnerTypeDisplay}.EstimateOmniBufSizeHint({seqVar}[__hi]);");
                sb.AppendLine($"{ind}    }}");
                sb.AppendLine($"{ind}}}");
                EmitBeginArrayTag(sb, f.FieldNumber, elemWtEnum, cntVar, "__arrHint", ind);
            }
            else
            {
                EmitBeginArrayTag(sb, f.FieldNumber, elemWtEnum, cntVar, "0", ind);
            }

            sb.AppendLine($"{ind}if ({seqVar} is not null)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    for (int __i = 0; __i < {cntVar}; __i++)");
            sb.AppendLine($"{ind}    {{");
            if (f.ElemIsSubMsg)
            {
                sb.AppendLine($"{ind}        var __elem = {seqVar}[__i];");
                sb.AppendLine($"{ind}        encoder.BeginContainer({f.InnerTypeDisplay}.EstimateOmniBufSizeHint(__elem));");
                if (!f.SubMsgIsValueType)
                {
                    sb.AppendLine($"{ind}        if (__elem is not null)");
                    sb.AppendLine($"{ind}        {{");
                    sb.AppendLine($"{ind}            {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, __elem, deterministic, depth + 2);");
                    sb.AppendLine($"{ind}        }}");
                }
                else
                {
                    sb.AppendLine($"{ind}        {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, __elem, deterministic, depth + 2);");
                }

                sb.AppendLine($"{ind}        encoder.EndContainer();");
            }
            else if (f.ElemUnityMath != UnityMathKind.None)
            {
                sb.AppendLine($"{ind}        global::OmniBuf.Unity.OmniBufUnityMath.Write{f.ElemUnityMath}Element(encoder, {seqVar}[__i]);");
            }
            else
            {
                string elemExpr = $"{seqVar}[__i]";
                EmitScalarValueWrite(sb, f.ElemScalar, f.ElemWireType, f.ElemEnumUnderlyingTypeName, elemExpr, ind + "        ");
            }

            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}encoder.EndArray();");
        }

        private static void EmitBeginArrayTag(StringBuilder sb, uint fieldNum, string elemWtEnum, string cntVar, string hintExpr, string ind)
        {
            ulong rawTag = ((ulong)fieldNum << 4) | 13UL;
            if (rawTag <= 127UL)
            {
                byte t1 = (byte)((rawTag << 1) | 1UL);
                sb.AppendLine($"{ind}encoder.BeginArrayFieldTag1(0x{t1:X2}, global::OmniBuf.OmniBufWireType.{elemWtEnum}, {cntVar}, {hintExpr});");
            }
            else if (rawTag <= 16_383UL)
            {
                ushort t2 = (ushort)((rawTag << 2) | 2UL);
                sb.AppendLine($"{ind}encoder.BeginArrayFieldTag2(0x{t2:X4}, global::OmniBuf.OmniBufWireType.{elemWtEnum}, {cntVar}, {hintExpr});");
            }
            else
            {
                sb.AppendLine($"{ind}encoder.BeginArrayField({fieldNum}u, global::OmniBuf.OmniBufWireType.{elemWtEnum}, {cntVar}, {hintExpr});");
            }
        }

        private static void EmitMapEncodeBody(StringBuilder sb, FieldModel f, string mapVar, string cntVar, string ind)
        {
            string keyWtEnum = WireTypeEnumName(f.MapKeyWireType);
            string valWtEnum = WireTypeEnumName(f.ElemWireType);
            sb.AppendLine($"{ind}if (depth + 1 > global::OmniBuf.OmniBufConstants.MaxNestingDepth) global::OmniBuf.OmniBufEncoder.ThrowMaxDepthExceeded(depth + 1);");
            sb.AppendLine($"{ind}encoder.BeginMapField({f.FieldNumber}u, global::OmniBuf.OmniBufWireType.{keyWtEnum}, global::OmniBuf.OmniBufWireType.{valWtEnum}, {cntVar});");
            sb.AppendLine($"{ind}if ({mapVar} is not null && {cntVar} > 0)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (deterministic && {cntVar} > 1)");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        var __keys = new {f.MapKeyTypeDisplay}[{cntVar}];");
            sb.AppendLine($"{ind}        int __ki = 0;");
            sb.AppendLine($"{ind}        foreach (var __k in {mapVar}.Keys) __keys[__ki++] = __k;");
            if (f.MapKeyScalar == ScalarKind.String)
            {
                sb.AppendLine($"{ind}        global::System.Array.Sort(__keys, global::OmniBuf.Utf8OrdinalStringComparer.Instance);");
            }
            else
            {
                sb.AppendLine($"{ind}        global::System.Array.Sort(__keys);");
            }

            sb.AppendLine($"{ind}        for (int __i = 0; __i < {cntVar}; __i++)");
            sb.AppendLine($"{ind}        {{");
            sb.AppendLine($"{ind}            var __mk = __keys[__i];");
            sb.AppendLine($"{ind}            var __mv = {mapVar}[__mk];");
            EmitScalarValueWrite(sb, f.MapKeyScalar, f.MapKeyWireType, f.MapKeyEnumUnderlyingTypeName, "__mk", ind + "            ");
            EmitMapValueWrite(sb, f, "__mv", ind + "            ");
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}    else");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        foreach (var __kv in {mapVar})");
            sb.AppendLine($"{ind}        {{");
            EmitScalarValueWrite(sb, f.MapKeyScalar, f.MapKeyWireType, f.MapKeyEnumUnderlyingTypeName, "__kv.Key", ind + "            ");
            EmitMapValueWrite(sb, f, "__kv.Value", ind + "            ");
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}    }}");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}encoder.EndMap();");
        }

        private static void EmitMapValueWrite(StringBuilder sb, FieldModel f, string valExpr, string ind)
        {
            if (f.ElemIsSubMsg)
            {
                sb.AppendLine($"{ind}encoder.BeginContainer();");
                if (!f.SubMsgIsValueType)
                {
                    sb.AppendLine($"{ind}if ({valExpr} is not null)");
                    sb.AppendLine($"{ind}{{");
                    sb.AppendLine($"{ind}    {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, {valExpr}, deterministic, depth + 2);");
                    sb.AppendLine($"{ind}}}");
                }
                else
                {
                    sb.AppendLine($"{ind}{f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, {valExpr}, deterministic, depth + 2);");
                }

                sb.AppendLine($"{ind}encoder.EndContainer();");
            }
            else if (f.ElemUnityMath != UnityMathKind.None)
            {
                sb.AppendLine($"{ind}global::OmniBuf.Unity.OmniBufUnityMath.Write{f.ElemUnityMath}Element(encoder, {valExpr});");
            }
            else
            {
                EmitScalarValueWrite(sb, f.ElemScalar, f.ElemWireType, f.ElemEnumUnderlyingTypeName, valExpr, ind);
            }
        }

        private static void EmitBeginSubMsgTag(StringBuilder sb, uint fieldNum, string sizeHintExpr, string ind)
        {
            ulong rawTag = ((ulong)fieldNum << 4) | 12UL;
            if (rawTag <= 127UL)
            {
                byte t1 = (byte)((rawTag << 1) | 1UL);
                sb.AppendLine($"{ind}encoder.BeginSubMsgFieldTag1(0x{t1:X2}, {sizeHintExpr});");
            }
            else if (rawTag <= 16_383UL)
            {
                ushort t2 = (ushort)((rawTag << 2) | 2UL);
                sb.AppendLine($"{ind}encoder.BeginSubMsgFieldTag2(0x{t2:X4}, {sizeHintExpr});");
            }
            else
            {
                sb.AppendLine($"{ind}encoder.BeginSubMsgField({fieldNum}u, {sizeHintExpr});");
            }
        }

        private static void EmitScalarFieldEncode(
            StringBuilder sb,
            FieldModel f,
            string expr,
            string fnum,
            string ind,
            bool forceNoOmit = false)
        {
            string valExpr = f.EnumUnderlyingTypeName is not null ? $"({f.EnumUnderlyingTypeName})({expr})" : expr;
            bool omit = f.OmitEmpty && !forceNoOmit;

            if (omit)
            {
                string cond = f.Scalar switch
                {
                    ScalarKind.Bool => $"if ({valExpr})",
                    ScalarKind.Float32 => $"if (global::OmniBuf.OmniBufConstants.SingleToUInt32Bits({valExpr}) != 0u)",
                    ScalarKind.Float64 => $"if (global::OmniBuf.OmniBufConstants.DoubleToUInt64Bits({valExpr}) != 0UL)",
                    ScalarKind.String => $"if (!string.IsNullOrEmpty({valExpr}))",
                    ScalarKind.Bytes => $"if ({valExpr} is not null && {valExpr}.Length > 0)",
                    _ => $"if ({valExpr} != 0)",
                };
                sb.AppendLine($"{ind}{cond}");
                sb.AppendLine($"{ind}{{");
                ind += "    ";
                EmitScalarFieldWriteCore(sb, f.FieldNumber, f.Scalar, f.WireType, valExpr, fnum, ind);
                sb.AppendLine($"{ind.Substring(0, ind.Length - 4)}}}");
                return;
            }

            EmitScalarFieldWriteCore(sb, f.FieldNumber, f.Scalar, f.WireType, valExpr, fnum, ind);
        }

        private static void EmitScalarFieldWriteCore(
            StringBuilder sb,
            uint fieldNum,
            ScalarKind scalar,
            byte wireType,
            string valExpr,
            string fnum,
            string ind)
        {
            if (scalar == ScalarKind.Bool)
            {
                ulong rawFalseTag = ((ulong)fieldNum << 4) | 2UL;
                if (rawFalseTag <= 127UL)
                {
                    byte t1 = (byte)((rawFalseTag << 1) | 1UL);
                    sb.AppendLine($"{ind}encoder.WriteBoolFieldTag1(0x{t1:X2}, {valExpr});");
                }
                else if (rawFalseTag <= 16_383UL)
                {
                    ushort t2 = (ushort)((rawFalseTag << 2) | 2UL);
                    sb.AppendLine($"{ind}encoder.WriteBoolFieldTag2(0x{t2:X4}, {valExpr});");
                }
                else
                {
                    sb.AppendLine($"{ind}encoder.WriteBoolField({fnum}, {valExpr});");
                }

                return;
            }

            ulong rawTag = ((ulong)fieldNum << 4) | (ulong)wireType;
            bool isTag1 = rawTag <= 127UL;
            bool isTag2 = !isTag1 && rawTag <= 16_383UL;
            string tagArg = isTag1
                ? $"0x{(byte)((rawTag << 1) | 1UL):X2}"
                : isTag2 ? $"0x{(ushort)((rawTag << 2) | 2UL):X4}" : fnum;
            string suffix = isTag1 ? "Tag1" : (isTag2 ? "Tag2" : string.Empty);

            switch (wireType)
            {
                case 0: // Uint
                    sb.AppendLine($"{ind}encoder.WriteUintField{suffix}({tagArg}, unchecked((ulong)({valExpr})));");
                    break;
                case 1: // Sint
                    sb.AppendLine($"{ind}encoder.WriteSintField{suffix}({tagArg}, (long)({valExpr}));");
                    break;
                case 4: // Fixed32
                    sb.AppendLine($"{ind}encoder.WriteFixed32Field{suffix}({tagArg}, unchecked((uint)({valExpr})));");
                    break;
                case 5: // Fixed64
                    sb.AppendLine($"{ind}encoder.WriteFixed64Field{suffix}({tagArg}, unchecked((ulong)({valExpr})));");
                    break;
                case 6: // Sfixed32
                    sb.AppendLine($"{ind}encoder.WriteSfixed32Field{suffix}({tagArg}, unchecked((int)({valExpr})));");
                    break;
                case 7: // Sfixed64
                    sb.AppendLine($"{ind}encoder.WriteSfixed64Field{suffix}({tagArg}, unchecked((long)({valExpr})));");
                    break;
                case 8: // Float32
                    sb.AppendLine($"{ind}encoder.WriteFloat32Field{suffix}({tagArg}, {valExpr});");
                    break;
                case 9: // Float64
                    sb.AppendLine($"{ind}encoder.WriteFloat64Field{suffix}({tagArg}, {valExpr});");
                    break;
                case 10: // String
                    sb.AppendLine($"{ind}encoder.WriteStringField{suffix}({tagArg}, {valExpr});");
                    break;
                case 11: // Bytes
                    sb.AppendLine($"{ind}encoder.WriteBytesField{suffix}({tagArg}, {valExpr} ?? global::System.ReadOnlySpan<byte>.Empty);");
                    break;
            }
        }

        private static void EmitScalarValueWrite(
            StringBuilder sb,
            ScalarKind scalar,
            byte wireType,
            string? enumUnder,
            string expr,
            string ind)
        {
            string valExpr = enumUnder is not null ? $"({enumUnder})({expr})" : expr;
            switch (wireType)
            {
                case 0:
                    sb.AppendLine($"{ind}encoder.WriteUintValue(unchecked((ulong)({valExpr})));");
                    break;
                case 1:
                    sb.AppendLine($"{ind}encoder.WriteSintValue((long)({valExpr}));");
                    break;
                case 2:
                case 3:
                    sb.AppendLine($"{ind}encoder.WriteBoolElement({valExpr});");
                    break;
                case 4:
                    sb.AppendLine($"{ind}encoder.WriteFixed32Value(unchecked((uint)({valExpr})));");
                    break;
                case 5:
                    sb.AppendLine($"{ind}encoder.WriteFixed64Value(unchecked((ulong)({valExpr})));");
                    break;
                case 6:
                    sb.AppendLine($"{ind}encoder.WriteSfixed32Value(unchecked((int)({valExpr})));");
                    break;
                case 7:
                    sb.AppendLine($"{ind}encoder.WriteSfixed64Value(unchecked((long)({valExpr})));");
                    break;
                case 8:
                    sb.AppendLine($"{ind}encoder.WriteFloat32Value({valExpr});");
                    break;
                case 9:
                    sb.AppendLine($"{ind}encoder.WriteFloat64Value({valExpr});");
                    break;
                case 10:
                    sb.AppendLine($"{ind}encoder.WriteStringValue({valExpr});");
                    break;
                case 11:
                    sb.AppendLine($"{ind}encoder.WriteBytesValue({valExpr} ?? global::System.ReadOnlySpan<byte>.Empty);");
                    break;
            }
        }

        private static bool IsCanonicalFastMessage(MessageModel m)
        {
            if (m.Fields.Count == 0 || m.Fields.Count > 32)
            {
                return false;
            }

            foreach (FieldModel f in m.Fields)
            {
                if (f.FieldNumber < 1u || f.FieldNumber > 1023u)
                {
                    return false;
                }

                switch (f.Category)
                {
                    case FieldCategory.Scalar:
                        break;
                    case FieldCategory.SubMsg:
                        break;
                    case FieldCategory.List:
                        if (f.ElemIsSubMsg)
                        {
                            break;
                        }

                        if (f.ElemEnumTypeName is not null)
                        {
                            return false;
                        }

                        if (f.ElemScalar == ScalarKind.String
                            || (f.ElemScalar == ScalarKind.UInt32 && f.ElemWireType == 0)
                            || (f.ElemScalar == ScalarKind.UInt64 && f.ElemWireType == 0)
                            || (f.ElemScalar == ScalarKind.Int32 && f.ElemWireType == 1))
                        {
                            break;
                        }

                        return false;
                    default:
                        return false;
                }
            }

            return true;
        }

        private static void EmitUnmarshalMethods(StringBuilder sb, MessageModel m, string ind)
        {
            string t = m.FullTypeName;
            bool canonical = IsCanonicalFastMessage(m);

            sb.AppendLine($"{ind}public static {t} UnmarshalOmniBuf(global::System.ReadOnlySpan<byte> data, global::OmniBuf.UnmarshalOptions options = default)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    options.ValidateMessageLength(data.Length);");
            sb.AppendLine($"{ind}    {t} result = new {t}();");
            if (canonical)
            {
                sb.AppendLine($"{ind}    if (data.Length == 0)");
                sb.AppendLine($"{ind}    {{");
                for (int i = 0; i < m.Fields.Count; i++)
                {
                    EmitFieldReset(sb, m.Fields[i], ind + "        ", "result");
                }

                sb.AppendLine($"{ind}        return result;");
                sb.AppendLine($"{ind}    }}");
                sb.AppendLine($"{ind}    if (global::OmniBuf.OmniBufSpanReader.TryRunPinned<{t}, OmniBufCanonicalDecoder>(data, ref result, 0, in options))");
                sb.AppendLine($"{ind}    {{");
                sb.AppendLine($"{ind}        return result;");
                sb.AppendLine($"{ind}    }}");
                sb.AppendLine($"{ind}    result = new {t}();");
            }

            sb.AppendLine($"{ind}    DecodeOmniBufInto(data, ref result, 0, in options, false);");
            sb.AppendLine($"{ind}    return result;");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();

            if (m.IsValueType)
            {
                sb.AppendLine($"{ind}public static void UnmarshalOmniBuf(global::System.ReadOnlySpan<byte> data, ref {t} target, global::OmniBuf.UnmarshalOptions options = default)");
                sb.AppendLine($"{ind}{{");
                sb.AppendLine($"{ind}    options.ValidateMessageLength(data.Length);");
                sb.AppendLine($"{ind}    DecodeOmniBufInto(data, ref target, 0, in options, false);");
                sb.AppendLine($"{ind}}}");
            }
            else
            {
                sb.AppendLine($"{ind}public static void UnmarshalOmniBuf(global::System.ReadOnlySpan<byte> data, {t} target, global::OmniBuf.UnmarshalOptions options = default)");
                sb.AppendLine($"{ind}{{");
                sb.AppendLine($"{ind}    if (target is null) throw new global::System.ArgumentNullException(nameof(target));");
                sb.AppendLine($"{ind}    options.ValidateMessageLength(data.Length);");
                sb.AppendLine($"{ind}    DecodeOmniBufInto(data, ref target, 0, in options, false);");
                sb.AppendLine($"{ind}}}");
            }

            sb.AppendLine();
            if (canonical)
            {
                EmitCanonicalDecoderMethods(sb, m, ind);
            }
            else
            {
                sb.AppendLine($"{ind}internal static bool TryDecodeOmniBufCanonical(ref global::OmniBuf.OmniBufSpanReader reader, ref {t} target, int depth, in global::OmniBuf.UnmarshalOptions options) => false;");
                sb.AppendLine();
            }

            sb.AppendLine($"{ind}internal static void DecodeOmniBufInto(global::System.ReadOnlySpan<byte> data, ref {t} target, int depth, in global::OmniBuf.UnmarshalOptions options, bool merge)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    int maxDepth = options.MaxNestingDepth;");
            sb.AppendLine($"{ind}    if (depth > maxDepth) global::OmniBuf.OmniBufDecoder.ThrowMaxDepthExceeded(depth, maxDepth);");

            bool useBitmask = m.Fields.Count <= 64;
            if (m.Fields.Count > 0)
            {
                if (useBitmask)
                {
                    sb.AppendLine($"{ind}    ulong seenMask = 0UL;");
                }
                else
                {
                    sb.AppendLine($"{ind}    var seenArr = new bool[{m.Fields.Count}];");
                }
            }

            sb.AppendLine($"{ind}    int pos = 0;");
            sb.AppendLine($"{ind}    while (pos < data.Length)");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        (uint fnum, global::OmniBuf.OmniBufWireType wt) = global::OmniBuf.OmniBufDecoder.ReadTag(data, ref pos);");
            sb.AppendLine($"{ind}        if (fnum == 0u)");
            sb.AppendLine($"{ind}        {{");
            sb.AppendLine($"{ind}            global::OmniBuf.SchemaMeta.ValidateField0(data, ref pos, wt, depth, options);");
            sb.AppendLine($"{ind}            continue;");
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}        switch (fnum)");
            sb.AppendLine($"{ind}        {{");

            for (int i = 0; i < m.Fields.Count; i++)
            {
                FieldModel f = m.Fields[i];
                string seenCheck = useBitmask ? $"((seenMask & (1UL << {i})) != 0UL)" : $"seenArr[{i}]";
                string markSeen = useBitmask ? $"seenMask |= (1UL << {i});" : $"seenArr[{i}] = true;";
                sb.AppendLine($"{ind}            case {f.FieldNumber}u:");
                sb.AppendLine($"{ind}            {{");
                EmitFieldDecodeCase(sb, f, seenCheck, markSeen, ind + "                ");
                sb.AppendLine($"{ind}                break;");
                sb.AppendLine($"{ind}            }}");
            }

            sb.AppendLine($"{ind}            default:");
            sb.AppendLine($"{ind}                global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
            sb.AppendLine($"{ind}                break;");
            sb.AppendLine($"{ind}        }}");
            sb.AppendLine($"{ind}    }}");

            if (m.Fields.Count > 0)
            {
                sb.AppendLine($"{ind}    if (!merge)");
                sb.AppendLine($"{ind}    {{");
                for (int i = 0; i < m.Fields.Count; i++)
                {
                    FieldModel f = m.Fields[i];
                    string notSeen = useBitmask ? $"(seenMask & (1UL << {i})) == 0UL" : $"!seenArr[{i}]";
                    sb.AppendLine($"{ind}        if ({notSeen})");
                    sb.AppendLine($"{ind}        {{");
                    EmitFieldReset(sb, f, ind + "            ");
                    sb.AppendLine($"{ind}        }}");
                }

                sb.AppendLine($"{ind}    }}");
            }

            sb.AppendLine($"{ind}}}");
            sb.AppendLine();
        }

        private static void EmitCanonicalDecoderMethods(StringBuilder sb, MessageModel m, string ind)
        {
            string t = m.FullTypeName;
            sb.AppendLine($"{ind}private readonly struct OmniBufCanonicalDecoder : global::OmniBuf.IOmniBufCanonicalDecoder<{t}>");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]");
            sb.AppendLine($"{ind}    public bool TryDecode(ref global::OmniBuf.OmniBufSpanReader reader, ref {t} target, int depth, in global::OmniBuf.UnmarshalOptions options) =>");
            sb.AppendLine($"{ind}        TryDecodeOmniBufCanonical(ref reader, ref target, depth, in options);");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();
            sb.AppendLine($"{ind}internal static bool TryDecodeOmniBufCanonical(ref global::OmniBuf.OmniBufSpanReader reader, ref {t} target, int depth, in global::OmniBuf.UnmarshalOptions options)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (depth > options.MaxNestingDepth) return false;");

            for (int i = 0; i < m.Fields.Count; i++)
            {
                FieldModel f = m.Fields[i];
                EmitCanonicalFieldMatch(sb, f, ind + "    ");
            }

            sb.AppendLine($"{ind}    return reader.IsAtEnd;");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();
        }

        private static void EmitCanonicalFieldMatch(StringBuilder sb, FieldModel f, string ind)
        {
            string target = "target." + f.MemberName;
            string castOpen = f.EnumTypeName is not null ? $"({f.EnumTypeName})(" : string.Empty;
            string castClose = f.EnumTypeName is not null ? ")" : string.Empty;

            if (f.Category == FieldCategory.Scalar && f.Scalar == ScalarKind.Bool)
            {
                ulong rawFalseTag = ((ulong)f.FieldNumber << 4) | 2UL;
                string matchExpr = rawFalseTag <= 127UL
                    ? $"reader.TryMatchBoolTag1(0x{(byte)((rawFalseTag << 1) | 1UL):X2}, out bool __b_{f.FieldNumber})"
                    : $"reader.TryMatchBoolTag2(0x{(ushort)((rawFalseTag << 2) | 2UL):X4}, out bool __b_{f.FieldNumber})";
                sb.AppendLine($"{ind}if ({matchExpr})");
                sb.AppendLine($"{ind}{{");
                sb.AppendLine($"{ind}    {target} = __b_{f.FieldNumber};");
                sb.AppendLine($"{ind}}}");
                sb.AppendLine($"{ind}else");
                sb.AppendLine($"{ind}{{");
                EmitFieldReset(sb, f, ind + "    ");
                sb.AppendLine($"{ind}}}");
                return;
            }

            ulong rawTag = ((ulong)f.FieldNumber << 4) | (ulong)f.WireType;
            string tagMatch = rawTag <= 127UL
                ? $"reader.MatchTag1(0x{(byte)((rawTag << 1) | 1UL):X2})"
                : $"reader.MatchTag2(0x{(ushort)((rawTag << 2) | 2UL):X4})";

            sb.AppendLine($"{ind}if ({tagMatch})");
            sb.AppendLine($"{ind}{{");
            string bi = ind + "    ";

            switch (f.Category)
            {
                case FieldCategory.Scalar:
                    EmitCanonicalScalarRead(sb, f, target, castOpen, castClose, bi);
                    break;

                case FieldCategory.SubMsg:
                    sb.AppendLine($"{bi}if (!reader.TryReadSubReader(out global::OmniBuf.OmniBufSpanReader __sr_{f.FieldNumber})) return false;");
                    if (f.SubMsgIsValueType)
                    {
                        sb.AppendLine($"{bi}{f.InnerTypeDisplay} __sv_{f.FieldNumber} = default;");
                        sb.AppendLine($"{bi}if (!{f.InnerTypeDisplay}.TryDecodeOmniBufCanonical(ref __sr_{f.FieldNumber}, ref __sv_{f.FieldNumber}, depth + 1, in options) || !__sr_{f.FieldNumber}.IsAtEnd) return false;");
                        sb.AppendLine($"{bi}{target} = __sv_{f.FieldNumber};");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}{f.InnerTypeDisplay} __so_{f.FieldNumber} = new {f.InnerTypeDisplay}();");
                        sb.AppendLine($"{bi}if (!{f.InnerTypeDisplay}.TryDecodeOmniBufCanonical(ref __sr_{f.FieldNumber}, ref __so_{f.FieldNumber}, depth + 1, in options) || !__sr_{f.FieldNumber}.IsAtEnd) return false;");
                        sb.AppendLine($"{bi}{target} = __so_{f.FieldNumber};");
                    }

                    break;

                case FieldCategory.List:
                    sb.AppendLine($"{bi}if (depth + 1 > options.MaxNestingDepth) return false;");
                    if (f.ElemIsSubMsg)
                    {
                        sb.AppendLine($"{bi}if (!reader.TryEnterTypedArray(global::OmniBuf.OmniBufWireType.SubMsg, in options, out global::OmniBuf.OmniBufSpanReader __ar_{f.FieldNumber}, out int __ac_{f.FieldNumber})) return false;");
                        sb.AppendLine($"{bi}var __al_{f.FieldNumber} = {target};");
                        sb.AppendLine($"{bi}if (__al_{f.FieldNumber} is null) {{ __al_{f.FieldNumber} = new {f.TypeDisplay}(global::System.Math.Min(__ac_{f.FieldNumber}, 4096)); {target} = __al_{f.FieldNumber}; }} else {{ __al_{f.FieldNumber}.Clear(); if (__al_{f.FieldNumber}.Capacity < __ac_{f.FieldNumber} && __ac_{f.FieldNumber} <= 4096) __al_{f.FieldNumber}.Capacity = __ac_{f.FieldNumber}; }}");
                        sb.AppendLine($"{bi}for (int __ai = 0; __ai < __ac_{f.FieldNumber}; __ai++)");
                        sb.AppendLine($"{bi}{{");
                        sb.AppendLine($"{bi}    if (!__ar_{f.FieldNumber}.TryReadSubReader(out global::OmniBuf.OmniBufSpanReader __er)) return false;");
                        sb.AppendLine($"{bi}    {f.InnerTypeDisplay} __ev = new {f.InnerTypeDisplay}();");
                        sb.AppendLine($"{bi}    if (!{f.InnerTypeDisplay}.TryDecodeOmniBufCanonical(ref __er, ref __ev, depth + 2, in options) || !__er.IsAtEnd) return false;");
                        sb.AppendLine($"{bi}    __al_{f.FieldNumber}.Add(__ev);");
                        sb.AppendLine($"{bi}}}");
                        sb.AppendLine($"{bi}if (!__ar_{f.FieldNumber}.IsAtEnd) return false;");
                    }
                    else if (f.ElemScalar == ScalarKind.String)
                    {
                        sb.AppendLine($"{bi}var __sl_{f.FieldNumber} = {target};");
                        sb.AppendLine($"{bi}if (!reader.TryReadStringList(in options, ref __sl_{f.FieldNumber})) return false;");
                        sb.AppendLine($"{bi}{target} = __sl_{f.FieldNumber}!;");
                    }
                    else if (f.ElemScalar == ScalarKind.UInt32)
                    {
                        sb.AppendLine($"{bi}var __ul_{f.FieldNumber} = {target};");
                        sb.AppendLine($"{bi}if (!reader.TryReadUint32List(in options, ref __ul_{f.FieldNumber})) return false;");
                        sb.AppendLine($"{bi}{target} = __ul_{f.FieldNumber}!;");
                    }
                    else if (f.ElemScalar == ScalarKind.UInt64)
                    {
                        sb.AppendLine($"{bi}var __u64l_{f.FieldNumber} = {target};");
                        sb.AppendLine($"{bi}if (!reader.TryReadUint64List(in options, ref __u64l_{f.FieldNumber})) return false;");
                        sb.AppendLine($"{bi}{target} = __u64l_{f.FieldNumber}!;");
                    }
                    else if (f.ElemScalar == ScalarKind.Int32)
                    {
                        sb.AppendLine($"{bi}var __il_{f.FieldNumber} = {target};");
                        sb.AppendLine($"{bi}if (!reader.TryReadSint32List(in options, ref __il_{f.FieldNumber})) return false;");
                        sb.AppendLine($"{bi}{target} = __il_{f.FieldNumber}!;");
                    }

                    break;
            }

            sb.AppendLine($"{ind}}}");
            sb.AppendLine($"{ind}else");
            sb.AppendLine($"{ind}{{");
            EmitFieldReset(sb, f, ind + "    ");
            sb.AppendLine($"{ind}}}");
        }

        private static void EmitCanonicalScalarRead(
            StringBuilder sb,
            FieldModel f,
            string target,
            string castOpen,
            string castClose,
            string ind)
        {
            string v = $"__v_{f.FieldNumber}";
            switch (f.Scalar)
            {
                case ScalarKind.Byte:
                    sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                    if (f.WireType == 1)
                    {
                        sb.AppendLine($"{ind}long {v}_s = global::OmniBuf.OmniBufConstants.ZigZagDecode64({v});");
                        sb.AppendLine($"{ind}if ({v}_s < 0 || {v}_s > byte.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(byte){v}_s{castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if ({v} > byte.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(byte){v}{castClose};");
                    }

                    break;
                case ScalarKind.UInt16:
                    sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                    if (f.WireType == 1)
                    {
                        sb.AppendLine($"{ind}long {v}_s = global::OmniBuf.OmniBufConstants.ZigZagDecode64({v});");
                        sb.AppendLine($"{ind}if ({v}_s < 0 || {v}_s > ushort.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(ushort){v}_s{castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if ({v} > ushort.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(ushort){v}{castClose};");
                    }

                    break;
                case ScalarKind.UInt32:
                    if (f.WireType is 4 or 6)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadFixed32(out uint {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}{v}{castClose};");
                    }
                    else if (f.WireType == 1)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((uint)global::OmniBuf.OmniBufConstants.ZigZagDecode64({v})){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(uint){v}{castClose};");
                    }

                    break;
                case ScalarKind.UInt64:
                    if (f.WireType is 5 or 7)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadFixed64(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}{v}{castClose};");
                    }
                    else if (f.WireType == 1)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((ulong)global::OmniBuf.OmniBufConstants.ZigZagDecode64({v})){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}{v}{castClose};");
                    }

                    break;
                case ScalarKind.SByte:
                    sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                    if (f.WireType == 0)
                    {
                        sb.AppendLine($"{ind}if ({v} > byte.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((sbyte)(byte){v}){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}long {v}_s = global::OmniBuf.OmniBufConstants.ZigZagDecode64({v});");
                        sb.AppendLine($"{ind}if ({v}_s < sbyte.MinValue || {v}_s > sbyte.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(sbyte){v}_s{castClose};");
                    }

                    break;
                case ScalarKind.Int16:
                    sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                    if (f.WireType == 0)
                    {
                        sb.AppendLine($"{ind}if ({v} > ushort.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((short)(ushort){v}){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}long {v}_s = global::OmniBuf.OmniBufConstants.ZigZagDecode64({v});");
                        sb.AppendLine($"{ind}if ({v}_s < short.MinValue || {v}_s > short.MaxValue) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(short){v}_s{castClose};");
                    }

                    break;
                case ScalarKind.Int32:
                    if (f.WireType is 6 or 4)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadFixed32(out uint {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((int){v}){castClose};");
                    }
                    else if (f.WireType == 0)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((int)(uint){v}){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}(int)global::OmniBuf.OmniBufConstants.ZigZagDecode64({v}){castClose};");
                    }

                    break;
                case ScalarKind.Int64:
                    if (f.WireType is 7 or 5)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadFixed64(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((long){v}){castClose};");
                    }
                    else if (f.WireType == 0)
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}unchecked((long){v}){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}if (!reader.TryReadVarint(out ulong {v})) return false;");
                        sb.AppendLine($"{ind}{target} = {castOpen}global::OmniBuf.OmniBufConstants.ZigZagDecode64({v}){castClose};");
                    }

                    break;
                case ScalarKind.Float32:
                    sb.AppendLine($"{ind}if (!reader.TryReadFixed32(out uint {v})) return false;");
                    sb.AppendLine($"{ind}{target} = global::OmniBuf.OmniBufConstants.UInt32BitsToSingle({v});");
                    break;
                case ScalarKind.Float64:
                    sb.AppendLine($"{ind}if (!reader.TryReadFixed64(out ulong {v})) return false;");
                    sb.AppendLine($"{ind}{target} = global::OmniBuf.OmniBufConstants.UInt64BitsToDouble({v});");
                    break;
                case ScalarKind.String:
                    sb.AppendLine($"{ind}if (!reader.TryReadString(out string {v})) return false;");
                    sb.AppendLine($"{ind}{target} = {v};");
                    break;
                case ScalarKind.Bytes:
                    sb.AppendLine($"{ind}if (!reader.TryReadBytes(out byte[] {v})) return false;");
                    sb.AppendLine($"{ind}{target} = {v};");
                    break;
            }
        }

        private static void EmitFieldDecodeCase(
            StringBuilder sb,
            FieldModel f,
            string seenCheck,
            string markSeen,
            string ind)
        {
            string target = "target." + f.MemberName;
            switch (f.Category)
            {
                case FieldCategory.Scalar:
                case FieldCategory.NullableScalar:
                    if (f.Scalar == ScalarKind.Bool)
                    {
                        sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.BoolFalse && wt != global::OmniBuf.OmniBufWireType.BoolTrue)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                        sb.AppendLine($"{ind}    break;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}{markSeen}");
                        sb.AppendLine($"{ind}{target} = wt == global::OmniBuf.OmniBufWireType.BoolTrue;");
                    }
                    else
                    {
                        string expectedWt = WireTypeEnumName(f.WireType);
                        sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.{expectedWt})");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                        sb.AppendLine($"{ind}    break;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}{markSeen}");
                        EmitScalarPayloadReadAssign(sb, f.Scalar, f.WireType, f.EnumTypeName, "data", "pos", target, ind);
                    }

                    break;

                case FieldCategory.UnityMath:
                    sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.SubMsg)");
                    sb.AppendLine($"{ind}{{");
                    sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                    sb.AppendLine($"{ind}    break;");
                    sb.AppendLine($"{ind}}}");
                    sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __msub = global::OmniBuf.OmniBufDecoder.ReadLenSlice(data, ref pos, 0);");
                    sb.AppendLine($"{ind}bool __already = {seenCheck} || merge;");
                    sb.AppendLine($"{ind}{markSeen}");
                    if (f.IsNullable)
                    {
                        sb.AppendLine($"{ind}{f.InnerTypeDisplay} __mInit = (__already && {target}.HasValue) ? {target}.Value : default;");
                        sb.AppendLine($"{ind}{target} = global::OmniBuf.Unity.OmniBufUnityMath.Read{f.UnityMath}(__msub, __mInit, depth + 1, options);");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{f.InnerTypeDisplay} __mInit = __already ? {target} : default;");
                        sb.AppendLine($"{ind}{target} = global::OmniBuf.Unity.OmniBufUnityMath.Read{f.UnityMath}(__msub, __mInit, depth + 1, options);");
                    }

                    break;

                case FieldCategory.SubMsg:
                    sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.SubMsg)");
                    sb.AppendLine($"{ind}{{");
                    sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                    sb.AppendLine($"{ind}    break;");
                    sb.AppendLine($"{ind}}}");
                    sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __sub = global::OmniBuf.OmniBufDecoder.ReadLenSlice(data, ref pos, 0);");
                    sb.AppendLine($"{ind}bool __already = {seenCheck} || merge;");
                    sb.AppendLine($"{ind}{markSeen}");
                    if (f.SubMsgIsValueType)
                    {
                        if (f.IsNullable)
                        {
                            sb.AppendLine($"{ind}{f.InnerTypeDisplay} __subVal = (__already && {target}.HasValue) ? {target}.Value : default;");
                            sb.AppendLine($"{ind}{f.InnerTypeDisplay}.DecodeOmniBufInto(__sub, ref __subVal, depth + 1, in options, __already);");
                            sb.AppendLine($"{ind}{target} = __subVal;");
                        }
                        else
                        {
                            sb.AppendLine($"{ind}{f.InnerTypeDisplay} __subVal = __already ? {target} : default;");
                            sb.AppendLine($"{ind}{f.InnerTypeDisplay}.DecodeOmniBufInto(__sub, ref __subVal, depth + 1, in options, __already);");
                            sb.AppendLine($"{ind}{target} = __subVal;");
                        }
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{f.InnerTypeDisplay} __subObj = (__already && {target} is not null) ? {target} : new {f.InnerTypeDisplay}();");
                        sb.AppendLine($"{ind}{f.InnerTypeDisplay}.DecodeOmniBufInto(__sub, ref __subObj, depth + 1, in options, __already);");
                        sb.AppendLine($"{ind}{target} = __subObj;");
                    }

                    break;

                case FieldCategory.List:
                case FieldCategory.Array:
                    {
                        string expectedElem = WireTypeEnumName(f.ElemWireType);
                        sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.Array)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                        sb.AppendLine($"{ind}    break;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}if (depth + 1 > maxDepth) global::OmniBuf.OmniBufDecoder.ThrowMaxDepthExceeded(depth + 1, maxDepth);");
                        sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __abody = global::OmniBuf.OmniBufDecoder.ReadLenSlice(data, ref pos, 2);");
                        sb.AppendLine($"{ind}if (!global::OmniBuf.OmniBufDecoder.TryParseTypedArrayHeader(__abody, global::OmniBuf.OmniBufWireType.{expectedElem}, out int __acnt, out int __ap))");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ThrowInvalidArrayHeader(\"field #{f.FieldNumber}\");");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}bool __already = {seenCheck} || merge;");
                        sb.AppendLine($"{ind}{markSeen}");

                        if (f.Category == FieldCategory.List)
                        {
                            sb.AppendLine($"{ind}var __list = {target};");
                            sb.AppendLine($"{ind}if (__list is null)");
                            sb.AppendLine($"{ind}{{");
                            sb.AppendLine($"{ind}    __list = new {f.TypeDisplay}(global::System.Math.Min(__acnt, 4096));");
                            sb.AppendLine($"{ind}    {target} = __list;");
                            sb.AppendLine($"{ind}}}");
                            sb.AppendLine($"{ind}else if (!__already)");
                            sb.AppendLine($"{ind}{{");
                            sb.AppendLine($"{ind}    __list.Clear();");
                            sb.AppendLine($"{ind}}}");
                            sb.AppendLine($"{ind}options.ValidateCollectionCount((long)__list.Count + __acnt);");
                            sb.AppendLine($"{ind}for (int __i = 0; __i < __acnt; __i++)");
                            sb.AppendLine($"{ind}{{");
                            EmitSequenceElemReadToVar(sb, f, "__abody", "__ap", "__elem", ind + "    ");
                            sb.AppendLine($"{ind}    __list.Add(__elem);");
                            sb.AppendLine($"{ind}}}");
                            sb.AppendLine($"{ind}if (__ap != __abody.Length) global::OmniBuf.OmniBufDecoder.ThrowTrailingArrayBytes();");
                        }
                        else
                        {
                            sb.AppendLine($"{ind}var __prev = __already ? {target} : null;");
                            sb.AppendLine($"{ind}int __prevLen = __prev is null ? 0 : __prev.Length;");
                            sb.AppendLine($"{ind}options.ValidateCollectionCount((long)__prevLen + __acnt);");
                            sb.AppendLine($"{ind}var __arr = new {f.InnerTypeDisplay}[__prevLen + __acnt];");
                            sb.AppendLine($"{ind}if (__prev is not null && __prevLen > 0) global::System.Array.Copy(__prev, __arr, __prevLen);");
                            sb.AppendLine($"{ind}for (int __i = 0; __i < __acnt; __i++)");
                            sb.AppendLine($"{ind}{{");
                            EmitSequenceElemReadToVar(sb, f, "__abody", "__ap", "__elem", ind + "    ");
                            sb.AppendLine($"{ind}    __arr[__prevLen + __i] = __elem;");
                            sb.AppendLine($"{ind}}}");
                            sb.AppendLine($"{ind}if (__ap != __abody.Length) global::OmniBuf.OmniBufDecoder.ThrowTrailingArrayBytes();");
                            sb.AppendLine($"{ind}{target} = __arr;");
                        }

                        break;
                    }

                case FieldCategory.Map:
                    {
                        string expectedKey = WireTypeEnumName(f.MapKeyWireType);
                        string expectedVal = WireTypeEnumName(f.ElemWireType);
                        sb.AppendLine($"{ind}if (wt != global::OmniBuf.OmniBufWireType.Map)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ValidateValue(data, ref pos, wt, depth, options);");
                        sb.AppendLine($"{ind}    break;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}if (depth + 1 > maxDepth) global::OmniBuf.OmniBufDecoder.ThrowMaxDepthExceeded(depth + 1, maxDepth);");
                        sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __mbody = global::OmniBuf.OmniBufDecoder.ReadLenSlice(data, ref pos, 3);");
                        sb.AppendLine($"{ind}if (!global::OmniBuf.OmniBufDecoder.TryParseTypedMapHeader(__mbody, global::OmniBuf.OmniBufWireType.{expectedKey}, global::OmniBuf.OmniBufWireType.{expectedVal}, out int __mcnt, out int __mp))");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    global::OmniBuf.OmniBufDecoder.ThrowInvalidMapHeader(\"field #{f.FieldNumber}\");");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}options.ValidateCollectionCount(__mcnt);");
                        sb.AppendLine($"{ind}bool __already = {seenCheck} || merge;");
                        sb.AppendLine($"{ind}{markSeen}");
                        sb.AppendLine($"{ind}var __map = {target};");
                        sb.AppendLine($"{ind}if (__map is null)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    __map = new {f.TypeDisplay}(global::System.Math.Min(__mcnt, 4096));");
                        sb.AppendLine($"{ind}    {target} = __map;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}else if (!__already)");
                        sb.AppendLine($"{ind}{{");
                        sb.AppendLine($"{ind}    __map.Clear();");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}for (int __i = 0; __i < __mcnt; __i++)");
                        sb.AppendLine($"{ind}{{");
                        EmitScalarPayloadReadToVar(sb, f.MapKeyScalar, f.MapKeyWireType, f.MapKeyEnumTypeName, f.MapKeyTypeDisplay!, "__mbody", "__mp", "__mk", ind + "    ");
                        EmitSequenceElemReadToVar(sb, f, "__mbody", "__mp", "__mv", ind + "    ");
                        sb.AppendLine($"{ind}    __map[__mk] = __mv;");
                        sb.AppendLine($"{ind}}}");
                        sb.AppendLine($"{ind}options.ValidateCollectionCount(__map.Count);");
                        sb.AppendLine($"{ind}if (__mp != __mbody.Length) global::OmniBuf.OmniBufDecoder.ThrowTrailingMapBytes();");
                        break;
                    }
            }
        }

        private static void EmitSequenceElemReadToVar(
            StringBuilder sb,
            FieldModel f,
            string spanVar,
            string posVar,
            string varName,
            string ind)
        {
            if (f.ElemIsSubMsg)
            {
                sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __esub = global::OmniBuf.OmniBufDecoder.ReadLenSlice({spanVar}, ref {posVar}, 0);");
                sb.AppendLine($"{ind}{f.InnerTypeDisplay} {varName} = new {f.InnerTypeDisplay}();");
                sb.AppendLine($"{ind}{f.InnerTypeDisplay}.DecodeOmniBufInto(__esub, ref {varName}, depth + 2, in options, false);");
            }
            else if (f.ElemUnityMath != UnityMathKind.None)
            {
                sb.AppendLine($"{ind}global::System.ReadOnlySpan<byte> __esub = global::OmniBuf.OmniBufDecoder.ReadLenSlice({spanVar}, ref {posVar}, 0);");
                sb.AppendLine($"{ind}{f.InnerTypeDisplay} {varName} = global::OmniBuf.Unity.OmniBufUnityMath.Read{f.ElemUnityMath}(__esub, depth + 2, options);");
            }
            else
            {
                EmitScalarPayloadReadToVar(sb, f.ElemScalar, f.ElemWireType, f.ElemEnumTypeName, f.InnerTypeDisplay, spanVar, posVar, varName, ind);
            }
        }

        private static void EmitScalarPayloadReadToVar(
            StringBuilder sb,
            ScalarKind scalar,
            byte wireType,
            string? enumType,
            string targetType,
            string spanVar,
            string posVar,
            string varName,
            string ind)
        {
            sb.AppendLine($"{ind}{targetType} {varName};");
            EmitScalarPayloadReadAssign(sb, scalar, wireType, enumType, spanVar, posVar, varName, ind);
        }

        private static void EmitScalarPayloadReadAssign(
            StringBuilder sb,
            ScalarKind scalar,
            byte wireType,
            string? enumType,
            string spanVar,
            string posVar,
            string lhs,
            string ind)
        {
            string castOpen = enumType is not null ? $"({enumType})(" : string.Empty;
            string castClose = enumType is not null ? ")" : string.Empty;

            switch (scalar)
            {
                case ScalarKind.Bool:
                    sb.AppendLine($"{ind}{lhs} = global::OmniBuf.OmniBufDecoder.ReadBoolElement({spanVar}, ref {posVar});");
                    break;
                case ScalarKind.Byte:
                    if (wireType == 1)
                    {
                        sb.AppendLine($"{ind}{{ long __v = global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})); if (__v < 0 || __v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint8 overflow ({{__v}})\"); {lhs} = {castOpen}(byte)__v{castClose}; }}");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{{ ulong __v = global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}); if (__v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint8 overflow ({{__v}})\"); {lhs} = {castOpen}(byte)__v{castClose}; }}");
                    }

                    break;
                case ScalarKind.UInt16:
                    if (wireType == 1)
                    {
                        sb.AppendLine($"{ind}{{ long __v = global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})); if (__v < 0 || __v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint16 overflow ({{__v}})\"); {lhs} = {castOpen}(ushort)__v{castClose}; }}");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{{ ulong __v = global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}); if (__v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint16 overflow ({{__v}})\"); {lhs} = {castOpen}(ushort)__v{castClose}; }}");
                    }

                    break;
                case ScalarKind.UInt32:
                    if (wireType is 4 or 6)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}global::OmniBuf.OmniBufDecoder.ReadFixed32({spanVar}, ref {posVar}){castClose};");
                    }
                    else if (wireType == 1)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((uint)global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}))){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}(uint)global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}){castClose};");
                    }

                    break;
                case ScalarKind.UInt64:
                    if (wireType is 5 or 7)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}global::OmniBuf.OmniBufDecoder.ReadFixed64({spanVar}, ref {posVar}){castClose};");
                    }
                    else if (wireType == 1)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((ulong)global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}))){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}){castClose};");
                    }

                    break;
                case ScalarKind.SByte:
                    if (wireType == 0)
                    {
                        sb.AppendLine($"{ind}{{ ulong __v = global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}); if (__v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int8 overflow ({{__v}})\"); {lhs} = {castOpen}unchecked((sbyte)(byte)__v){castClose}; }}");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{{ long __v = global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})); if (__v < sbyte.MinValue || __v > sbyte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int8 overflow ({{__v}})\"); {lhs} = {castOpen}(sbyte)__v{castClose}; }}");
                    }

                    break;
                case ScalarKind.Int16:
                    if (wireType == 0)
                    {
                        sb.AppendLine($"{ind}{{ ulong __v = global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar}); if (__v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int16 overflow ({{__v}})\"); {lhs} = {castOpen}unchecked((short)(ushort)__v){castClose}; }}");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{{ long __v = global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})); if (__v < short.MinValue || __v > short.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int16 overflow ({{__v}})\"); {lhs} = {castOpen}(short)__v{castClose}; }}");
                    }

                    break;
                case ScalarKind.Int32:
                    if (wireType is 6 or 4)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((int)global::OmniBuf.OmniBufDecoder.ReadFixed32({spanVar}, ref {posVar})){castClose};");
                    }
                    else if (wireType == 0)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((int)(uint)global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}(int)global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})){castClose};");
                    }

                    break;
                case ScalarKind.Int64:
                    if (wireType is 7 or 5)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((long)global::OmniBuf.OmniBufDecoder.ReadFixed64({spanVar}, ref {posVar})){castClose};");
                    }
                    else if (wireType == 0)
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}unchecked((long)global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{lhs} = {castOpen}global::OmniBuf.OmniBufConstants.ZigZagDecode64(global::OmniBuf.OmniBufDecoder.ReadVarint({spanVar}, ref {posVar})){castClose};");
                    }

                    break;
                case ScalarKind.Float32:
                    sb.AppendLine($"{ind}{lhs} = global::OmniBuf.OmniBufConstants.UInt32BitsToSingle(global::OmniBuf.OmniBufDecoder.ReadFixed32({spanVar}, ref {posVar}));");
                    break;
                case ScalarKind.Float64:
                    sb.AppendLine($"{ind}{lhs} = global::OmniBuf.OmniBufConstants.UInt64BitsToDouble(global::OmniBuf.OmniBufDecoder.ReadFixed64({spanVar}, ref {posVar}));");
                    break;
                case ScalarKind.String:
                    sb.AppendLine($"{ind}{lhs} = global::OmniBuf.OmniBufDecoder.ReadString({spanVar}, ref {posVar});");
                    break;
                case ScalarKind.Bytes:
                    sb.AppendLine($"{ind}{lhs} = global::OmniBuf.OmniBufDecoder.ReadLenSlice({spanVar}, ref {posVar}, 0).ToArray();");
                    break;
            }
        }

        private static void EmitFieldReset(StringBuilder sb, FieldModel f, string ind, string targetVar = "target")
        {
            string target = targetVar + "." + f.MemberName;
            switch (f.Category)
            {
                case FieldCategory.NullableScalar:
                    sb.AppendLine($"{ind}{target} = null;");
                    break;
                case FieldCategory.Scalar:
                    if (f.Scalar == ScalarKind.String)
                    {
                        sb.AppendLine($"{ind}{target} = string.Empty;");
                    }
                    else if (f.Scalar == ScalarKind.Bytes)
                    {
                        sb.AppendLine($"{ind}{target} = global::System.Array.Empty<byte>();");
                    }
                    else
                    {
                        sb.AppendLine($"{ind}{target} = default;");
                    }

                    break;
                case FieldCategory.UnityMath:
                    sb.AppendLine($"{ind}{target} = default;");
                    break;
                case FieldCategory.SubMsg:
                    sb.AppendLine($"{ind}{target} = default;");
                    break;
                case FieldCategory.List:
                    sb.AppendLine($"{ind}if ({target} is not null) {target}.Clear(); else {target} = new {f.TypeDisplay}();");
                    break;
                case FieldCategory.Array:
                    sb.AppendLine($"{ind}{target} = global::System.Array.Empty<{f.InnerTypeDisplay}>();");
                    break;
                case FieldCategory.Map:
                    sb.AppendLine($"{ind}if ({target} is not null) {target}.Clear(); else {target} = new {f.TypeDisplay}();");
                    break;
            }
        }

        private static void EmitSchemaMetaMethods(StringBuilder sb, MessageModel m, string ind)
        {
            string escapedTypeName = EscapeStringLiteral(m.SchemaTypeName);

            sb.AppendLine($"{ind}public static global::OmniBuf.SchemaMeta? BuildOmniBufSchemaMeta(int depth = 1)");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{ind}    if (depth + 1 > global::OmniBuf.OmniBufConstants.MaxNestingDepth) return null;");
            sb.AppendLine($"{ind}    var meta = new global::OmniBuf.SchemaMeta");
            sb.AppendLine($"{ind}    {{");
            sb.AppendLine($"{ind}        TypeName = \"{escapedTypeName}\",");
            sb.AppendLine($"{ind}    }};");
            foreach (FieldModel f in m.Fields)
            {
                string escapedField = EscapeStringLiteral(f.SchemaName);
                sb.AppendLine($"{ind}    meta.Fields[{f.FieldNumber}u] = \"{escapedField}\";");
                if (!m.IsCyclic && f.Category == FieldCategory.SubMsg && !f.SubMsgIsCyclic)
                {
                    sb.AppendLine($"{ind}    if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                    sb.AppendLine($"{ind}    {{");
                    sb.AppendLine($"{ind}        var __cm = {f.InnerTypeDisplay}.BuildOmniBufSchemaMeta(depth + 2);");
                    sb.AppendLine($"{ind}        if (__cm is not null) meta.Children[{f.FieldNumber}u] = __cm;");
                    sb.AppendLine($"{ind}    }}");
                }
                else if (!m.IsCyclic && (f.Category is FieldCategory.List or FieldCategory.Array or FieldCategory.Map) && f.ElemIsSubMsg && !f.SubMsgIsCyclic)
                {
                    sb.AppendLine($"{ind}    if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                    sb.AppendLine($"{ind}    {{");
                    sb.AppendLine($"{ind}        var __cm = {f.InnerTypeDisplay}.BuildOmniBufSchemaMeta(depth + 2);");
                    sb.AppendLine($"{ind}        if (__cm is not null) meta.Children[{f.FieldNumber}u] = __cm;");
                    sb.AppendLine($"{ind}    }}");
                }
                else if (f.Category == FieldCategory.UnityMath || f.ElemUnityMath != UnityMathKind.None)
                {
                    UnityMathKind mk = f.Category == FieldCategory.UnityMath ? f.UnityMath : f.ElemUnityMath;
                    sb.AppendLine($"{ind}    if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                    sb.AppendLine($"{ind}    {{");
                    sb.AppendLine($"{ind}        meta.Children[{f.FieldNumber}u] = global::OmniBuf.Unity.OmniBufUnityMath.Build{mk}SchemaMeta();");
                    sb.AppendLine($"{ind}    }}");
                }
            }

            sb.AppendLine($"{ind}    return meta;");
            sb.AppendLine($"{ind}}}");
            sb.AppendLine();

            sb.AppendLine($"{ind}internal static global::OmniBuf.SchemaMeta? BuildOmniBufValueSchemaMeta({m.FullTypeName} value, int depth, global::System.Collections.Generic.HashSet<object>? active)");
            sb.AppendLine($"{ind}{{");
            if (!m.IsValueType)
            {
                sb.AppendLine($"{ind}    if (value is null || depth + 1 > global::OmniBuf.OmniBufConstants.MaxNestingDepth) return null;");
                sb.AppendLine($"{ind}    active ??= new global::System.Collections.Generic.HashSet<object>(global::OmniBuf.OmniBufReferenceEqualityComparer.Instance);");
                sb.AppendLine($"{ind}    if (!active.Add(value)) return null;");
                sb.AppendLine($"{ind}    try");
                sb.AppendLine($"{ind}    {{");
            }
            else
            {
                sb.AppendLine($"{ind}    if (depth + 1 > global::OmniBuf.OmniBufConstants.MaxNestingDepth) return null;");
            }

            string bi = m.IsValueType ? ind + "    " : ind + "        ";
            sb.AppendLine($"{bi}var meta = new global::OmniBuf.SchemaMeta");
            sb.AppendLine($"{bi}{{");
            sb.AppendLine($"{bi}    TypeName = \"{escapedTypeName}\",");
            sb.AppendLine($"{bi}}};");
            foreach (FieldModel f in m.Fields)
            {
                string escapedField = EscapeStringLiteral(f.SchemaName);
                sb.AppendLine($"{bi}meta.Fields[{f.FieldNumber}u] = \"{escapedField}\";");
                if (f.Category == FieldCategory.SubMsg)
                {
                    sb.AppendLine($"{bi}if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth)");
                    sb.AppendLine($"{bi}{{");
                    if (f.IsNullable && f.SubMsgIsValueType)
                    {
                        sb.AppendLine($"{bi}    if (value.{f.MemberName}.HasValue)");
                        sb.AppendLine($"{bi}    {{");
                        sb.AppendLine($"{bi}        var __cm = {f.InnerTypeDisplay}.BuildOmniBufValueSchemaMeta(value.{f.MemberName}.Value, depth + 2, active);");
                        sb.AppendLine($"{bi}        if (__cm is not null) meta.Children[{f.FieldNumber}u] = __cm;");
                        sb.AppendLine($"{bi}    }}");
                    }
                    else if (f.IsNullable)
                    {
                        sb.AppendLine($"{bi}    if (value.{f.MemberName} is {{ }} __sv)");
                        sb.AppendLine($"{bi}    {{");
                        sb.AppendLine($"{bi}        var __cm = {f.InnerTypeDisplay}.BuildOmniBufValueSchemaMeta(__sv, depth + 2, active);");
                        sb.AppendLine($"{bi}        if (__cm is not null) meta.Children[{f.FieldNumber}u] = __cm;");
                        sb.AppendLine($"{bi}    }}");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}    var __cm = {f.InnerTypeDisplay}.BuildOmniBufValueSchemaMeta(value.{f.MemberName}, depth + 2, active);");
                        sb.AppendLine($"{bi}    if (__cm is not null) meta.Children[{f.FieldNumber}u] = __cm;");
                    }

                    sb.AppendLine($"{bi}}}");
                }
                else if ((f.Category is FieldCategory.List or FieldCategory.Array) && f.ElemIsSubMsg)
                {
                    sb.AppendLine($"{bi}if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth && value.{f.MemberName} is not null)");
                    sb.AppendLine($"{bi}{{");
                    sb.AppendLine($"{bi}    global::OmniBuf.SchemaMeta? __merged = null;");
                    sb.AppendLine($"{bi}    foreach (var __it in value.{f.MemberName})");
                    sb.AppendLine($"{bi}    {{");
                    if (!f.SubMsgIsValueType)
                    {
                        sb.AppendLine($"{bi}        if (__it is null) continue;");
                    }

                    sb.AppendLine($"{bi}        __merged = global::OmniBuf.SchemaMeta.Merge(__merged, {f.InnerTypeDisplay}.BuildOmniBufValueSchemaMeta(__it, depth + 2, active));");
                    sb.AppendLine($"{bi}    }}");
                    sb.AppendLine($"{bi}    if (__merged is not null) meta.Children[{f.FieldNumber}u] = __merged;");
                    sb.AppendLine($"{bi}}}");
                }
                else if (f.Category == FieldCategory.Map && f.ElemIsSubMsg)
                {
                    sb.AppendLine($"{bi}if (depth + 3 <= global::OmniBuf.OmniBufConstants.MaxNestingDepth && value.{f.MemberName} is not null)");
                    sb.AppendLine($"{bi}{{");
                    sb.AppendLine($"{bi}    global::OmniBuf.SchemaMeta? __merged = null;");
                    sb.AppendLine($"{bi}    foreach (var __kv in value.{f.MemberName})");
                    sb.AppendLine($"{bi}    {{");
                    if (!f.SubMsgIsValueType)
                    {
                        sb.AppendLine($"{bi}        if (__kv.Value is null) continue;");
                    }

                    sb.AppendLine($"{bi}        __merged = global::OmniBuf.SchemaMeta.Merge(__merged, {f.InnerTypeDisplay}.BuildOmniBufValueSchemaMeta(__kv.Value, depth + 2, active));");
                    sb.AppendLine($"{bi}    }}");
                    sb.AppendLine($"{bi}    if (__merged is not null) meta.Children[{f.FieldNumber}u] = __merged;");
                    sb.AppendLine($"{bi}}}");
                }
            }

            sb.AppendLine($"{bi}return meta;");
            if (!m.IsValueType)
            {
                sb.AppendLine($"{ind}    }}");
                sb.AppendLine($"{ind}    finally");
                sb.AppendLine($"{ind}    {{");
                sb.AppendLine($"{ind}        active.Remove(value);");
                sb.AppendLine($"{ind}    }}");
            }

            sb.AppendLine($"{ind}}}");
        }

        private static void EmitOpaqueViewClass(StringBuilder sb, MessageModel m, string ind)
        {
            string opName = "Opaque" + m.Name;
            string bi = ind + "    ";
            sb.AppendLine($"{ind}public struct {opName} : global::OmniBuf.IOmniBufDirtyFieldWriter");
            sb.AppendLine($"{ind}{{");
            sb.AppendLine($"{bi}private readonly global::System.ReadOnlyMemory<byte> _raw;");
            sb.AppendLine($"{bi}private ulong _dirtyMaskLow;");
            sb.AppendLine($"{bi}private global::System.Collections.Generic.HashSet<uint>? _dirtyOverflow;");

            foreach (FieldModel f in m.Fields)
            {
                if (f.Category is FieldCategory.Scalar or FieldCategory.SubMsg)
                {
                    string backingType = f.Category == FieldCategory.SubMsg
                        ? f.InnerTypeDisplay + "?"
                        : (f.Scalar == ScalarKind.String ? "string?" : (f.Scalar == ScalarKind.Bytes ? "byte[]?" : f.TypeDisplay));
                    sb.AppendLine($"{bi}private {backingType} _dirty_{f.FieldNumber};");
                }
            }

            sb.AppendLine();
            sb.AppendLine($"{bi}public {opName}(byte[] raw) : this(new global::System.ReadOnlyMemory<byte>(raw ?? global::System.Array.Empty<byte>())) {{ }}");
            sb.AppendLine($"{bi}public {opName}(global::System.ReadOnlyMemory<byte> raw)");
            sb.AppendLine($"{bi}{{");
            sb.AppendLine($"{bi}    _raw = raw;");
            sb.AppendLine($"{bi}    _dirtyMaskLow = 0UL;");
            sb.AppendLine($"{bi}    _dirtyOverflow = null;");
            foreach (FieldModel f in m.Fields)
            {
                if (f.Category is FieldCategory.Scalar or FieldCategory.SubMsg)
                {
                    sb.AppendLine($"{bi}    _dirty_{f.FieldNumber} = default;");
                }
            }

            sb.AppendLine($"{bi}}}");
            sb.AppendLine($"{bi}public readonly global::System.ReadOnlySpan<byte> RawSpan => _raw.Span;");
            sb.AppendLine();
            sb.AppendLine($"{bi}private readonly bool IsDirty(uint fieldNum) => fieldNum < 64u ? (_dirtyMaskLow & (1UL << (int)fieldNum)) != 0UL : (_dirtyOverflow is not null && _dirtyOverflow.Contains(fieldNum));");
            sb.AppendLine($"{bi}private void MarkDirty(uint fieldNum) {{ if (fieldNum < 64u) _dirtyMaskLow |= (1UL << (int)fieldNum); else (_dirtyOverflow ??= new global::System.Collections.Generic.HashSet<uint>()).Add(fieldNum); }}");
            sb.AppendLine();

            foreach (FieldModel f in m.Fields)
            {
                if (f.Category == FieldCategory.Scalar)
                {
                    EmitOpaqueScalarProperty(sb, f, bi);
                }
                else if (f.Category == FieldCategory.SubMsg)
                {
                    sb.AppendLine($"{bi}public {f.InnerTypeDisplay}? {f.MemberName}");
                    sb.AppendLine($"{bi}{{");
                    sb.AppendLine($"{bi}    readonly get");
                    sb.AppendLine($"{bi}    {{");
                    sb.AppendLine($"{bi}        if (IsDirty({f.FieldNumber}u)) return _dirty_{f.FieldNumber};");
                    sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadSubMsgSpan(_raw.Span, {f.FieldNumber}u, out global::System.ReadOnlySpan<byte> sub)) return null;");
                    sb.AppendLine($"{bi}        return {f.InnerTypeDisplay}.UnmarshalOmniBuf(sub);");
                    sb.AppendLine($"{bi}    }}");
                    sb.AppendLine($"{bi}    set");
                    sb.AppendLine($"{bi}    {{");
                    sb.AppendLine($"{bi}        _dirty_{f.FieldNumber} = value;");
                    sb.AppendLine($"{bi}        MarkDirty({f.FieldNumber}u);");
                    sb.AppendLine($"{bi}    }}");
                    sb.AppendLine($"{bi}}}");
                    sb.AppendLine();

                    if (f.SubMsgOpaqueNestedStrings is not null)
                    {
                        foreach ((string nestedProp, uint nestedFn) in f.SubMsgOpaqueNestedStrings)
                        {
                            sb.AppendLine($"{bi}public readonly string Get{f.MemberName}{nestedProp}()");
                            sb.AppendLine($"{bi}{{");
                            sb.AppendLine($"{bi}    if (IsDirty({f.FieldNumber}u)) return _dirty_{f.FieldNumber} is null ? string.Empty : _dirty_{f.FieldNumber}.{nestedProp};");
                            sb.AppendLine($"{bi}    return global::OmniBuf.OmniBufOpaque.TryReadNestedString(_raw.Span, {f.FieldNumber}u, {nestedFn}u, out string v) ? v : string.Empty;");
                            sb.AppendLine($"{bi}}}");
                            sb.AppendLine();
                        }
                    }
                }
            }

            sb.AppendLine($"{bi}public readonly byte[] MarshalOmniBuf() =>");
            sb.AppendLine($"{bi}    global::OmniBuf.OmniBufOpaque.SpliceFieldsStruct(_raw.Span, _dirtyMaskLow, _dirtyOverflow, in this);");
            sb.AppendLine();
            sb.AppendLine($"{bi}public readonly bool TryMarshal(out byte[] result, out string? error) =>");
            sb.AppendLine($"{bi}    global::OmniBuf.OmniBufOpaque.TrySpliceFieldsStruct(_raw.Span, _dirtyMaskLow, _dirtyOverflow, in this, out result, out error);");
            sb.AppendLine();
            sb.AppendLine($"{bi}readonly void global::OmniBuf.IOmniBufDirtyFieldWriter.WriteDirtyField(global::OmniBuf.OmniBufEncoder encoder, uint fieldNum)");
            sb.AppendLine($"{bi}{{");
            sb.AppendLine($"{bi}    switch (fieldNum)");
            sb.AppendLine($"{bi}    {{");
            foreach (FieldModel f in m.Fields)
            {
                if (f.Category == FieldCategory.Scalar)
                {
                    sb.AppendLine($"{bi}        case {f.FieldNumber}u:");
                    string expr = f.Scalar == ScalarKind.String
                        ? $"_dirty_{f.FieldNumber} ?? string.Empty"
                        : $"_dirty_{f.FieldNumber}";
                    EmitScalarFieldEncode(sb, f, expr, f.FieldNumber.ToString(CultureInfo.InvariantCulture) + "u", bi + "            ", forceNoOmit: true);
                    sb.AppendLine($"{bi}            break;");
                }
                else if (f.Category == FieldCategory.SubMsg)
                {
                    sb.AppendLine($"{bi}        case {f.FieldNumber}u:");
                    sb.AppendLine($"{bi}            if (_dirty_{f.FieldNumber} is {{ }} __ds_{f.FieldNumber})");
                    sb.AppendLine($"{bi}            {{");
                    EmitBeginSubMsgTag(sb, f.FieldNumber, $"{f.InnerTypeDisplay}.EstimateOmniBufSizeHint(__ds_{f.FieldNumber})", bi + "                ");
                    sb.AppendLine($"{bi}                {f.InnerTypeDisplay}.EncodeOmniBufFields(encoder, __ds_{f.FieldNumber}, true, 1);");
                    sb.AppendLine($"{bi}                encoder.EndSubMsg();");
                    sb.AppendLine($"{bi}            }}");
                    sb.AppendLine($"{bi}            break;");
                }
            }

            sb.AppendLine($"{bi}    }}");
            sb.AppendLine($"{bi}}}");
            sb.AppendLine($"{ind}}}");
        }

        private static void EmitOpaqueScalarProperty(StringBuilder sb, FieldModel f, string bi)
        {
            string castOpen = f.EnumTypeName is not null ? $"({f.EnumTypeName})(" : string.Empty;
            string castClose = f.EnumTypeName is not null ? ")" : string.Empty;
            string dirtyReturn = f.Scalar == ScalarKind.String
                ? $"_dirty_{f.FieldNumber} ?? string.Empty"
                : (f.Scalar == ScalarKind.Bytes ? $"_dirty_{f.FieldNumber} ?? global::System.Array.Empty<byte>()" : $"_dirty_{f.FieldNumber}");
            sb.AppendLine($"{bi}public {f.TypeDisplay} {f.MemberName}");
            sb.AppendLine($"{bi}{{");
            sb.AppendLine($"{bi}    readonly get");
            sb.AppendLine($"{bi}    {{");
            sb.AppendLine($"{bi}        if (IsDirty({f.FieldNumber}u)) return {dirtyReturn};");
            switch (f.Scalar)
            {
                case ScalarKind.Bool:
                    sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadBool(_raw.Span, {f.FieldNumber}u, out bool v) && v;");
                    break;
                case ScalarKind.String:
                    sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadString(_raw.Span, {f.FieldNumber}u, out string v) ? v : string.Empty;");
                    break;
                case ScalarKind.Bytes:
                    sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadBytes(_raw.Span, {f.FieldNumber}u, out byte[] v) ? v : global::System.Array.Empty<byte>();");
                    break;
                case ScalarKind.Float32:
                    sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadFixed32(_raw.Span, {f.FieldNumber}u, global::OmniBuf.OmniBufWireType.Float32, out uint bits) ? global::OmniBuf.OmniBufConstants.UInt32BitsToSingle(bits) : 0f;");
                    break;
                case ScalarKind.Float64:
                    sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadFixed64(_raw.Span, {f.FieldNumber}u, global::OmniBuf.OmniBufWireType.Float64, out ulong bits) ? global::OmniBuf.OmniBufConstants.UInt64BitsToDouble(bits) : 0d;");
                    break;
                case ScalarKind.Byte:
                    if (f.WireType == 1)
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadSint(_raw.Span, {f.FieldNumber}u, out long v)) return default;");
                        sb.AppendLine($"{bi}        if (v < 0 || v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint8 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(byte)v{castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadUint(_raw.Span, {f.FieldNumber}u, out ulong v)) return default;");
                        sb.AppendLine($"{bi}        if (v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint8 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(byte)v{castClose};");
                    }

                    break;
                case ScalarKind.UInt16:
                    if (f.WireType == 1)
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadSint(_raw.Span, {f.FieldNumber}u, out long v)) return default;");
                        sb.AppendLine($"{bi}        if (v < 0 || v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint16 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(ushort)v{castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadUint(_raw.Span, {f.FieldNumber}u, out ulong v)) return default;");
                        sb.AppendLine($"{bi}        if (v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: uint16 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(ushort)v{castClose};");
                    }

                    break;
                case ScalarKind.SByte:
                    if (f.WireType == 0)
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadUint(_raw.Span, {f.FieldNumber}u, out ulong v)) return default;");
                        sb.AppendLine($"{bi}        if (v > byte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int8 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}unchecked((sbyte)(byte)v){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadSint(_raw.Span, {f.FieldNumber}u, out long v)) return default;");
                        sb.AppendLine($"{bi}        if (v < sbyte.MinValue || v > sbyte.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int8 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(sbyte)v{castClose};");
                    }

                    break;
                case ScalarKind.Int16:
                    if (f.WireType == 0)
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadUint(_raw.Span, {f.FieldNumber}u, out ulong v)) return default;");
                        sb.AppendLine($"{bi}        if (v > ushort.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int16 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}unchecked((short)(ushort)v){castClose};");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}        if (!global::OmniBuf.OmniBufOpaque.TryReadSint(_raw.Span, {f.FieldNumber}u, out long v)) return default;");
                        sb.AppendLine($"{bi}        if (v < short.MinValue || v > short.MaxValue) throw new global::OmniBuf.OmniBufException($\"omnibuf: int16 overflow ({{v}})\");");
                        sb.AppendLine($"{bi}        return {castOpen}(short)v{castClose};");
                    }

                    break;
                default:
                    if (f.WireType == 1)
                    {
                        sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadSint(_raw.Span, {f.FieldNumber}u, out long v) ? {castOpen}unchecked(({f.EnumUnderlyingTypeName ?? f.TypeDisplay})v){castClose} : default;");
                    }
                    else if (f.WireType is 4 or 6)
                    {
                        string wtName = WireTypeEnumName(f.WireType);
                        sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadFixed32(_raw.Span, {f.FieldNumber}u, global::OmniBuf.OmniBufWireType.{wtName}, out uint v) ? {castOpen}unchecked(({f.EnumUnderlyingTypeName ?? f.TypeDisplay})v){castClose} : default;");
                    }
                    else if (f.WireType is 5 or 7)
                    {
                        string wtName = WireTypeEnumName(f.WireType);
                        sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadFixed64(_raw.Span, {f.FieldNumber}u, global::OmniBuf.OmniBufWireType.{wtName}, out ulong v) ? {castOpen}unchecked(({f.EnumUnderlyingTypeName ?? f.TypeDisplay})v){castClose} : default;");
                    }
                    else
                    {
                        sb.AppendLine($"{bi}        return global::OmniBuf.OmniBufOpaque.TryReadUint(_raw.Span, {f.FieldNumber}u, out ulong v) ? {castOpen}unchecked(({f.EnumUnderlyingTypeName ?? f.TypeDisplay})v){castClose} : default;");
                    }

                    break;
            }

            sb.AppendLine($"{bi}    }}");
            sb.AppendLine($"{bi}    set");
            sb.AppendLine($"{bi}    {{");
            sb.AppendLine($"{bi}        _dirty_{f.FieldNumber} = value;");
            sb.AppendLine($"{bi}        MarkDirty({f.FieldNumber}u);");
            sb.AppendLine($"{bi}    }}");
            sb.AppendLine($"{bi}}}");
            sb.AppendLine();
        }

        private static string WireTypeEnumName(byte wt) => wt switch
        {
            0 => "Uint",
            1 => "Sint",
            2 => "BoolFalse",
            3 => "BoolTrue",
            4 => "Fixed32",
            5 => "Fixed64",
            6 => "Sfixed32",
            7 => "Sfixed64",
            8 => "Float32",
            9 => "Float64",
            10 => "String",
            11 => "Bytes",
            12 => "SubMsg",
            13 => "Array",
            14 => "Map",
            _ => "Extended",
        };

        private static string ToSnakeCase(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return name;
            }

            var sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c))
                {
                    if (i > 0 && name[i - 1] != '_' && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                    {
                        sb.Append('_');
                    }

                    sb.Append(char.ToLowerInvariant(c));
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string EscapeStringLiteral(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"");

        private static string SanitizeHintName(string fullName)
        {
            var sb = new StringBuilder(fullName.Length);
            foreach (char c in fullName)
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            }

            return sb.ToString();
        }

        private enum FieldCategory
        {
            Scalar,
            NullableScalar,
            SubMsg,
            UnityMath,
            List,
            Array,
            Map,
        }

        private enum ScalarKind
        {
            None,
            Bool,
            Byte,
            UInt16,
            UInt32,
            UInt64,
            SByte,
            Int16,
            Int32,
            Int64,
            Float32,
            Float64,
            String,
            Bytes,
        }

        private enum UnityMathKind
        {
            None,
            Vector2,
            Vector3,
            Vector4,
            Quaternion,
            Color,
            Color32,
            Bounds,
            Rect,
        }

        private sealed class MessageCandidate
        {
            public MessageCandidate(MessageModel? model, List<Diagnostic> diagnostics)
            {
                Model = model;
                Diagnostics = diagnostics;
            }

            public MessageModel? Model { get; }
            public List<Diagnostic> Diagnostics { get; }
        }

        private sealed class ContainerTypeInfo
        {
            public ContainerTypeInfo(string name, string keyword)
            {
                Name = name;
                Keyword = keyword;
            }

            public string Name { get; }
            public string Keyword { get; }
        }

        private sealed class MessageModel
        {
            public MessageModel(
                string Namespace,
                List<ContainerTypeInfo> Containers,
                string Name,
                string FullTypeName,
                string TypeKeyword,
                bool IsValueType,
                string SchemaTypeName,
                bool GenerateOpaque,
                bool IsCyclic,
                string HintName,
                List<FieldModel> Fields)
            {
                this.Namespace = Namespace;
                this.Containers = Containers;
                this.Name = Name;
                this.FullTypeName = FullTypeName;
                this.TypeKeyword = TypeKeyword;
                this.IsValueType = IsValueType;
                this.SchemaTypeName = SchemaTypeName;
                this.GenerateOpaque = GenerateOpaque;
                this.IsCyclic = IsCyclic;
                this.HintName = HintName;
                this.Fields = Fields;
            }

            public string Namespace { get; }
            public List<ContainerTypeInfo> Containers { get; }
            public string Name { get; }
            public string FullTypeName { get; }
            public string TypeKeyword { get; }
            public bool IsValueType { get; }
            public string SchemaTypeName { get; }
            public bool GenerateOpaque { get; }
            public bool IsCyclic { get; }
            public string HintName { get; }
            public List<FieldModel> Fields { get; }
        }

        private sealed class FieldModel
        {
            public FieldModel(
                string MemberName,
                bool IsProperty,
                uint FieldNumber,
                string SchemaName,
                FieldCategory Category,
                string TypeDisplay,
                string InnerTypeDisplay,
                byte WireType,
                ScalarKind Scalar = ScalarKind.None,
                string? EnumTypeName = null,
                string? EnumUnderlyingTypeName = null,
                bool IsNullable = false,
                bool SubMsgIsValueType = false,
                bool SubMsgIsCyclic = false,
                UnityMathKind UnityMath = UnityMathKind.None,
                byte ElemWireType = 0,
                ScalarKind ElemScalar = ScalarKind.None,
                string? ElemEnumTypeName = null,
                string? ElemEnumUnderlyingTypeName = null,
                bool ElemIsSubMsg = false,
                UnityMathKind ElemUnityMath = UnityMathKind.None,
                string? MapKeyTypeDisplay = null,
                byte MapKeyWireType = 0,
                ScalarKind MapKeyScalar = ScalarKind.None,
                string? MapKeyEnumTypeName = null,
                string? MapKeyEnumUnderlyingTypeName = null,
                List<(string MemberName, uint FieldNum)>? SubMsgOpaqueNestedStrings = null,
                bool OmitEmpty = false)
            {
                this.MemberName = MemberName;
                this.IsProperty = IsProperty;
                this.FieldNumber = FieldNumber;
                this.SchemaName = SchemaName;
                this.Category = Category;
                this.TypeDisplay = TypeDisplay;
                this.InnerTypeDisplay = InnerTypeDisplay;
                this.WireType = WireType;
                this.Scalar = Scalar;
                this.EnumTypeName = EnumTypeName;
                this.EnumUnderlyingTypeName = EnumUnderlyingTypeName;
                this.IsNullable = IsNullable;
                this.SubMsgIsValueType = SubMsgIsValueType;
                this.SubMsgIsCyclic = SubMsgIsCyclic;
                this.UnityMath = UnityMath;
                this.ElemWireType = ElemWireType;
                this.ElemScalar = ElemScalar;
                this.ElemEnumTypeName = ElemEnumTypeName;
                this.ElemEnumUnderlyingTypeName = ElemEnumUnderlyingTypeName;
                this.ElemIsSubMsg = ElemIsSubMsg;
                this.ElemUnityMath = ElemUnityMath;
                this.MapKeyTypeDisplay = MapKeyTypeDisplay;
                this.MapKeyWireType = MapKeyWireType;
                this.MapKeyScalar = MapKeyScalar;
                this.MapKeyEnumTypeName = MapKeyEnumTypeName;
                this.MapKeyEnumUnderlyingTypeName = MapKeyEnumUnderlyingTypeName;
                this.SubMsgOpaqueNestedStrings = SubMsgOpaqueNestedStrings;
                this.OmitEmpty = OmitEmpty;
            }

            public string MemberName { get; }
            public bool IsProperty { get; }
            public uint FieldNumber { get; }
            public string SchemaName { get; }
            public FieldCategory Category { get; }
            public string TypeDisplay { get; }
            public string InnerTypeDisplay { get; }
            public byte WireType { get; }
            public ScalarKind Scalar { get; }
            public string? EnumTypeName { get; }
            public string? EnumUnderlyingTypeName { get; }
            public bool IsNullable { get; }
            public bool SubMsgIsValueType { get; }
            public bool SubMsgIsCyclic { get; }
            public UnityMathKind UnityMath { get; }
            public byte ElemWireType { get; }
            public ScalarKind ElemScalar { get; }
            public string? ElemEnumTypeName { get; }
            public string? ElemEnumUnderlyingTypeName { get; }
            public bool ElemIsSubMsg { get; }
            public UnityMathKind ElemUnityMath { get; }
            public string? MapKeyTypeDisplay { get; }
            public byte MapKeyWireType { get; }
            public ScalarKind MapKeyScalar { get; }
            public string? MapKeyEnumTypeName { get; }
            public string? MapKeyEnumUnderlyingTypeName { get; }
            public List<(string MemberName, uint FieldNum)>? SubMsgOpaqueNestedStrings { get; }
            public bool OmitEmpty { get; }
        }
    }
}
