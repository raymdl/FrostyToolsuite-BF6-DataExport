using Mono.Cecil;
using Mono.Cecil.Cil;

AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
{
    Console.Error.WriteLine(eventArgs.ExceptionObject);
    Environment.Exit(1);
};

if (args.Length == 3 && args[0] == "--descriptor")
{
    using FileStream stream = File.OpenRead(Path.GetFullPath(args[1]));
    using BinaryReader reader = new BinaryReader(stream);
    uint riff = reader.ReadUInt32();
    _ = reader.ReadUInt32();
    uint ebxt = ReadBigEndianUInt32(reader);
    uint refl = ReadBigEndianUInt32(reader);
    _ = reader.ReadUInt32();
    if (riff != 0x46464952 || ebxt != 0x45425854 || (refl != 0x5245464c && refl != 0x52464c32))
        throw new InvalidDataException("Not a supported EBXT/REFL descriptor.");

    int guidCount = reader.ReadInt32();
    Guid[] guids = Enumerable.Range(0, guidCount).Select(_ =>
    {
        byte[] record = reader.ReadBytes(20);
        if (record.Length != 20)
            throw new EndOfStreamException("Incomplete 20-byte BF6 GUID record.");
        return new Guid(record.AsSpan(4, 16));
    }).ToArray();
    int classCount = reader.ReadInt32();
    DescriptorClass[] classes = Enumerable.Range(0, classCount).Select(index => new DescriptorClass(
        index, reader.ReadUInt32(), reader.ReadInt32(), reader.ReadUInt16(),
        (ushort)(reader.ReadUInt16() >> 1), reader.ReadUInt16(), reader.ReadUInt16())).ToArray();
    int fieldCount = reader.ReadInt32();
    DescriptorField[] fields = Enumerable.Range(0, fieldCount).Select(_ => new DescriptorField(
        reader.ReadUInt32(), reader.ReadUInt32(), (ushort)(reader.ReadUInt16() >> 1), reader.ReadUInt16())).ToArray();

    using AssemblyDefinition descriptorSdk = AssemblyDefinition.ReadAssembly(Path.GetFullPath(args[2]));
    Guid targetGuid = Guid.Parse("d3fa862f-0f3d-8dfd-e679-ca4dee1cf5a5");
    DescriptorClass targetClass = classes.Single(c => c.NameHash == 0x8917a4d3 && guids[c.Index] == targetGuid);
    Console.WriteLine($"TARGET index={targetClass.Index} guid={guids[targetClass.Index]} flags=0x{targetClass.Type:x4} size={targetClass.Size} align={targetClass.Alignment}");
    foreach (DescriptorField field in fields.Skip(targetClass.FieldIndex).Take(targetClass.FieldCount))
    {
        DescriptorClass? referenced = field.ClassRef < classes.Length ? classes[field.ClassRef] : null;
        string referenceText = referenced == null ? "<none>" : $"index={referenced.Value.Index} hash={referenced.Value.NameHash:x8} flags=0x{referenced.Value.Type:x4} guid={guids[referenced.Value.Index]}";
        string[] sdkTypes = referenced == null ? [] : descriptorSdk.MainModule.Types
            .Where(t => t.Name.EndsWith(referenced.Value.NameHash.ToString("x8"), StringComparison.OrdinalIgnoreCase))
            .Select(t => t.FullName).ToArray();
        Console.WriteLine($"  field={field.NameHash:x8} offset={field.DataOffset} flags=0x{field.Type:x4} classRef={field.ClassRef} => {referenceText} sdk=[{string.Join(",", sdkTypes)}]");
    }
    return 0;
}

if (args.Length == 2 && args[0] == "--verify-repair")
{
    using AssemblyDefinition verifiedAssembly = AssemblyDefinition.ReadAssembly(Path.GetFullPath(args[1]));
    TypeDefinition verifiedTarget = verifiedAssembly.MainModule.GetType("FrostySdk.Ebx.Struct_8917a4d3")
        ?? throw new InvalidDataException("Target type was not found.");
    CustomAttribute verifiedClassMeta = verifiedTarget.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.EbxClassMetaAttribute");
    Console.WriteLine($"REFERENCES [{string.Join(",", verifiedAssembly.MainModule.AssemblyReferences.Select(r => r.FullName))}]");
    Console.WriteLine($"TYPE base={verifiedTarget.BaseType?.FullName} meta=[{string.Join(",", verifiedClassMeta.ConstructorArguments.Select(a => a.Value))}]");
    foreach (PropertyDefinition property in verifiedTarget.Properties.Where(p => p.Name.StartsWith("Field_")))
    {
        CustomAttribute hash = property.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.HashAttribute");
        CustomAttribute meta = property.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.EbxFieldMetaAttribute");
        CustomAttribute index = property.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.FieldIndexAttribute");
        Console.WriteLine($"  {index.ConstructorArguments[0].Value}: {property.Name} {property.PropertyType.FullName} hash={hash.ConstructorArguments[0].Value} meta=[{string.Join(",", meta.ConstructorArguments.Select(a => a.Value ?? "null"))}]");
    }
    MethodDefinition verifiedConstructor = verifiedTarget.Methods.Single(m => m.IsConstructor && !m.IsStatic);
    MethodReference constructorCall = (MethodReference)verifiedConstructor.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == ".ctor").Operand;
    Console.WriteLine($"CTOR base-call={constructorCall.DeclaringType.FullName} initialized=[{string.Join(",", verifiedConstructor.Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld).Select(i => ((FieldReference)i.Operand).Name))}]");
    return 0;
}

if (args.Length == 2 && args[0] == "--inspect")
{
    using AssemblyDefinition inspectedAssembly = AssemblyDefinition.ReadAssembly(Path.GetFullPath(args[1]));
    string[] fieldNames =
    [
        "Field_aea9bf7d", "Field_c1f31ebc", "Field_e5706b0d",
        "Field_399ec248", "Field_adc82a47", "Field_c054acfa",
        "Field_acd335bd", "Field_6e9eb902", "Field_be62f9c0"
    ];

    foreach (string fieldName in fieldNames)
    {
        Console.WriteLine($"FIELD {fieldName}");
        foreach (TypeDefinition type in inspectedAssembly.MainModule.Types)
        {
            foreach (PropertyDefinition property in type.Properties.Where(p => p.Name == fieldName).Take(4))
            {
                Console.WriteLine($"  {type.FullName} :: {property.PropertyType.FullName}");
                foreach (CustomAttribute attribute in property.CustomAttributes)
                {
                    string ctorArgs = string.Join(",", attribute.ConstructorArguments.Select(a => a.Value));
                    Console.WriteLine($"    {attribute.AttributeType.FullName}({ctorArgs})");
                }
            }
        }
    }

    string[] detailTypes = ["FrostySdk.Ebx.Struct_8917a4d3", "FrostySdk.Ebx.Class_4f220143", "FrostySdk.Ebx.Struct_3a5ad84c", "FrostySdk.Ebx.Class_e16cbda1", "FrostySdk.Ebx.Class_24ea529e"];
    foreach (string detailType in detailTypes)
    {
        TypeDefinition? type = inspectedAssembly.MainModule.GetType(detailType);
        if (type == null) continue;
        Console.WriteLine($"TYPE {type.FullName} base={type.BaseType?.FullName}");
        foreach (FieldDefinition field in type.Fields)
            Console.WriteLine($"  BACKING {field.Attributes} {field.FieldType.FullName} {field.Name}");
        foreach (MethodDefinition method in type.Methods.Where(m => m.IsConstructor || m.IsGetter || m.IsSetter))
        {
            Console.WriteLine($"  METHOD {method.Name}");
            if (!method.HasBody) continue;
            foreach (var instruction in method.Body.Instructions)
                Console.WriteLine($"    {instruction}");
        }
    }
    return 0;
}

if (args.Length == 3 && args[0] == "--repair-live")
{
    string liveSourcePath = Path.GetFullPath(args[1]);
    string liveOutputPath = Path.GetFullPath(args[2]);
    if (string.Equals(liveSourcePath, liveOutputPath, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The output must not overwrite the source SDK.");

    using AssemblyDefinition liveAssembly = AssemblyDefinition.ReadAssembly(liveSourcePath);
    ModuleDefinition module = liveAssembly.MainModule;
    TypeDefinition liveTarget = module.GetType("FrostySdk.Ebx.Struct_8917a4d3")
        ?? throw new InvalidDataException("Target type was not found.");
    TypeDefinition liveParent = module.GetType("FrostySdk.Ebx.Class_3d09dcb7")
        ?? throw new InvalidDataException("Parent type was not found.");

    if (liveTarget.BaseType?.FullName == "System.Object")
        liveTarget.BaseType = liveParent;
    else if (liveTarget.BaseType?.FullName != liveParent.FullName)
        throw new InvalidDataException($"Unexpected target base: {liveTarget.BaseType?.FullName}");

    CustomAttribute classMeta = liveTarget.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.EbxClassMetaAttribute");
    classMeta.ConstructorArguments[0] = new CustomAttributeArgument(module.TypeSystem.UInt16, (ushort)0x0030);
    classMeta.ConstructorArguments[1] = new CustomAttributeArgument(module.TypeSystem.Byte, (byte)8);
    classMeta.ConstructorArguments[2] = new CustomAttributeArgument(module.TypeSystem.UInt16, (ushort)160);

    TypeReference listPointerType = liveTarget.Fields.Single(f => f.Name == "_Field_aea9bf7d").FieldType;
    TypeReference pointerType = module.GetType("FrostySdk.Ebx.Class_e16cbda1")
        .Properties.Single(p => p.Name == "Field_399ec248").PropertyType;
    TypeReference cstringType = module.GetType("FrostySdk.Ebx.Struct_3a5ad84c")
        .Properties.Single(p => p.Name == "Field_c054acfa").PropertyType;
    TypeReference structType = module.GetType("FrostySdk.Ebx.Struct_a4595c45");
    TypeReference guidType = module.GetType("FrostySdk.Ebx.Class_d2baaa3b")
        .Properties.Single(p => p.Name == "Field_acd335bd").PropertyType;
    TypeReference enumType = module.GetType("FrostySdk.Ebx.Enum_181f688d");

    (string Name, int Index, int Hash, uint Offset, ushort Flags, bool IsArray, ushort ArrayFlags, TypeReference Type, bool Initialize)[] definitions =
    [
        ("Field_aea9bf7d", 1, unchecked((int)0xaea9bf7d), 96, 0x0040, true, 0x0034, listPointerType, true),
        ("Field_c1f31ebc", 2, unchecked((int)0xc1f31ebc), 104, 0x0040, true, 0x0034, listPointerType, true),
        ("Field_e5706b0d", 3, unchecked((int)0xe5706b0d), 120, 0x0040, true, 0x0034, listPointerType, true),
        ("Field_399ec248", 4, unchecked((int)0x399ec248), 112, 0x0030, false, 0, pointerType, false),
        ("Field_adc82a47", 5, unchecked((int)0xadc82a47), 128, 0x0070, false, 0, cstringType, true),
        ("Field_c054acfa", 6, unchecked((int)0xc054acfa), 24, 0x0020, false, 0, structType, true),
        ("Field_acd335bd", 7, unchecked((int)0xacd335bd), 136, 0x0150, false, 0, guidType, false),
        ("Field_6e9eb902", 8, unchecked((int)0x6e9eb902), 152, 0x0080, false, 0, enumType, false),
        ("Field_be62f9c0", 9, unchecked((int)0xbe62f9c0), 156, 0x00a0, false, 0, module.TypeSystem.Boolean, false)
    ];

    MethodDefinition constructor = liveTarget.Methods.Single(m => m.IsConstructor && !m.IsStatic);
    Instruction baseCall = constructor.Body.Instructions.Single(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == ".ctor");
    MethodDefinition parentConstructor = liveParent.Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
    baseCall.Operand = module.ImportReference(parentConstructor);

    PropertyDefinition attributeTemplate = liveTarget.Properties.Single(p => p.Name == "Field_aea9bf7d");
    MethodReference hashCtor = attributeTemplate.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.HashAttribute").Constructor;
    CustomAttribute fieldMetaTemplate = attributeTemplate.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.EbxFieldMetaAttribute");
    MethodReference fieldMetaCtor = fieldMetaTemplate.Constructor;
    MethodReference fieldIndexCtor = attributeTemplate.CustomAttributes.Single(a => a.AttributeType.FullName == "FrostySdk.Attributes.FieldIndexAttribute").Constructor;
    MethodReference listCtor = new MethodReference(".ctor", module.TypeSystem.Void, listPointerType) { HasThis = true };

    ILProcessor il = constructor.Body.GetILProcessor();
    foreach ((string name, int index, int hash, uint offset, ushort flags, bool isArray, ushort arrayFlags, TypeReference propertyType, bool initialize) in definitions)
    {
        PropertyDefinition? property = liveTarget.Properties.SingleOrDefault(p => p.Name == name);
        FieldDefinition backingField;
        if (property == null)
        {
            backingField = new FieldDefinition("_" + name, FieldAttributes.Family, propertyType);
            liveTarget.Fields.Add(backingField);
            property = AddProperty(liveTarget, backingField, name);
        }
        else
        {
            backingField = liveTarget.Fields.Single(f => f.Name == "_" + name);
        }

        property.CustomAttributes.Clear();
        CustomAttribute hashAttribute = new CustomAttribute(hashCtor);
        hashAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Int32, hash));
        property.CustomAttributes.Add(hashAttribute);
        CustomAttribute metaAttribute = new CustomAttribute(fieldMetaCtor);
        metaAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.UInt16, flags));
        metaAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.UInt32, offset));
        metaAttribute.ConstructorArguments.Add(new CustomAttributeArgument(fieldMetaTemplate.ConstructorArguments[2].Type, null));
        metaAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Boolean, isArray));
        metaAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.UInt16, arrayFlags));
        property.CustomAttributes.Add(metaAttribute);
        CustomAttribute indexAttribute = new CustomAttribute(fieldIndexCtor);
        indexAttribute.ConstructorArguments.Add(new CustomAttributeArgument(module.TypeSystem.Int32, index));
        property.CustomAttributes.Add(indexAttribute);

        bool alreadyInitialized = constructor.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && i.Operand == backingField);
        if (initialize && !alreadyInitialized)
        {
            il.InsertBefore(baseCall, il.Create(OpCodes.Ldarg_0));
            if (propertyType is GenericInstanceType)
                il.InsertBefore(baseCall, il.Create(OpCodes.Newobj, listCtor));
            else if (propertyType.IsValueType)
            {
                il.InsertBefore(baseCall, il.Create(OpCodes.Ldflda, backingField));
                il.InsertBefore(baseCall, il.Create(OpCodes.Initobj, propertyType));
                continue;
            }
            else
            {
                MethodDefinition valueCtor = propertyType.Resolve().Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
                il.InsertBefore(baseCall, il.Create(OpCodes.Newobj, module.ImportReference(valueCtor)));
            }
            il.InsertBefore(baseCall, il.Create(OpCodes.Stfld, backingField));
        }
    }

    Directory.CreateDirectory(Path.GetDirectoryName(liveOutputPath)!);
    liveAssembly.Write(liveOutputPath);
    Console.WriteLine($"Live descriptor repair written: {liveOutputPath}");
    return 0;
}

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: OfflineSdkRepair <source-sdk> <output-sdk> | --repair-live <source-sdk> <output-sdk>");
    return 2;
}

const string targetName = "FrostySdk.Ebx.Struct_8917a4d3";
const string parentName = "FrostySdk.Ebx.Class_3d09dcb7";

string sourcePath = Path.GetFullPath(args[0]);
string outputPath = Path.GetFullPath(args[1]);

if (string.Equals(sourcePath, outputPath, StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException("The output must not overwrite the source SDK.");
}

using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(sourcePath);
TypeDefinition target = assembly.MainModule.GetType(targetName)
    ?? throw new InvalidDataException($"Target type was not found: {targetName}");
TypeDefinition parent = assembly.MainModule.GetType(parentName)
    ?? throw new InvalidDataException($"Parent type was not found: {parentName}");

if (target.BaseType?.FullName != "System.Object")
{
    throw new InvalidDataException(
        $"Refusing to patch unexpected base type: {target.BaseType?.FullName ?? "<null>"}");
}

string[] requiredIdentityMembers = ["GetInstanceGuid", "SetInstanceGuid"];
foreach (string member in requiredIdentityMembers)
{
    if (!parent.Methods.Any(method => method.Name == member))
    {
        throw new InvalidDataException($"Confirmed parent lacks required method: {member}");
    }
}

target.BaseType = parent;
Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
assembly.Write(outputPath);

Console.WriteLine($"Patched: {target.FullName}");
Console.WriteLine($"Base type: {target.BaseType.FullName}");
Console.WriteLine($"Output: {outputPath}");
return 0;

static uint ReadBigEndianUInt32(BinaryReader reader)
{
    byte[] bytes = reader.ReadBytes(4);
    Array.Reverse(bytes);
    return BitConverter.ToUInt32(bytes);
}

static PropertyDefinition AddProperty(TypeDefinition type, FieldDefinition backingField, string name)
{
    MethodAttributes methodAttributes = MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.Virtual;
    MethodDefinition getter = new MethodDefinition("get_" + name, methodAttributes, backingField.FieldType);
    ILProcessor getterIl = getter.Body.GetILProcessor();
    getterIl.Append(getterIl.Create(OpCodes.Ldarg_0));
    getterIl.Append(getterIl.Create(OpCodes.Ldfld, backingField));
    getterIl.Append(getterIl.Create(OpCodes.Ret));

    MethodDefinition setter = new MethodDefinition("set_" + name, methodAttributes, type.Module.TypeSystem.Void);
    setter.Parameters.Add(new ParameterDefinition("value", ParameterAttributes.None, backingField.FieldType));
    ILProcessor setterIl = setter.Body.GetILProcessor();
    setterIl.Append(setterIl.Create(OpCodes.Ldarg_0));
    setterIl.Append(setterIl.Create(OpCodes.Ldarg_1));
    setterIl.Append(setterIl.Create(OpCodes.Stfld, backingField));
    setterIl.Append(setterIl.Create(OpCodes.Ret));

    type.Methods.Add(getter);
    type.Methods.Add(setter);
    PropertyDefinition property = new PropertyDefinition(name, PropertyAttributes.None, backingField.FieldType)
    {
        GetMethod = getter,
        SetMethod = setter
    };
    type.Properties.Add(property);
    return property;
}

readonly record struct DescriptorClass(int Index, uint NameHash, int FieldIndex, ushort FieldCount, ushort Type, ushort Size, ushort Alignment);
readonly record struct DescriptorField(uint NameHash, uint DataOffset, ushort Type, ushort ClassRef);
