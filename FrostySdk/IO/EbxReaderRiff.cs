using FrostySdk.Attributes;
using FrostySdk.Ebx;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace FrostySdk.IO
{

    public class EbxReaderRiff : EbxReaderV2
    {
        private List<uint> dataOffsets = new List<uint>();
        private List<uint> pointerOffsets = new List<uint>();
        private List<uint> resourceRefOffsets = new List<uint>();
        private List<uint> importOffsets = new List<uint>();
        private List<uint> typeInfoOffsets = new List<uint>();

        private long dataStartOffset;


        public EbxReaderRiff(Stream InStream, FileSystemManager fs, bool inPatched)
            : base(InStream, true)
        {
            if (std == null && fs != null && fs.HasFileInMemoryFs("SharedTypeDescriptors.ebx"))
            {
                std = new EbxSharedTypeDescriptors(fs, "SharedTypeDescriptors.ebx");
                if (fs.HasFileInMemoryFs("SharedTypeDescriptors_patch.ebx"))
                {
                    patchStd = new EbxSharedTypeDescriptors(fs, "SharedTypeDescriptors_patch.ebx");
                }
            }

            Position = 0;
            patched = inPatched;

            // RIFF
            magic = (EbxVersion)ReadUInt();
            if (magic != EbxVersion.Version6)
            {
                throw new InvalidDataException("Ebx not in RIFF format."); // RIFX and LIST
            }
            uint size = ReadUInt();

            // EBX
            uint ebxHeader = ReadUInt(Endian.Big);
            if (ebxHeader != (uint)RiffEbxSection.EBX && ebxHeader != (uint)RiffEbxSection.EBXS) // EBXS ????
            {
                throw new InvalidDataException("Not valid EBX/EBXS.");
            }

            // EBXD
            if (ReadUInt(Endian.Big) != (uint)RiffEbxSection.EBXD)
            {
                throw new InvalidDataException("Not valid EBXD chunk.");
            }

            uint ebxdSize = ReadUInt();

            long ebxdOffset = Position;

            Pad(16);

            dataStartOffset = Position;

            Position = ebxdOffset + ebxdSize;

            Pad(2);

            // EFIX
            if (ReadUInt(Endian.Big) != (uint)RiffEbxSection.EFIX)
            {
                throw new InvalidDataException("Not valid EFIX chunk.");
            }
            uint efixSize = ReadUInt();

            long efixOffset = Position;

            fileGuid = ReadGuid();
            uint classGuidCount = ReadUInt();

            for (int i = 0; i < classGuidCount; i++)
            {
                classGuids.Add(ReadGuid());
            }

            uint signatureCount = ReadUInt();

            for (int i = 0; i < signatureCount; i++)
            {
                byte[] signature = ReadBytes(4);
                {
                    Guid classGuid = classGuids[i];
                    byte[] classGuidBytes = classGuid.ToByteArray();

                byte[] typeInfoGuidByteArray = new byte[16];
                Array.Copy(classGuidBytes, 4, typeInfoGuidByteArray, 0, 12);
                Array.Copy(signature, 0, typeInfoGuidByteArray, 12, 4);

                Guid typeInfoGuid = new Guid(typeInfoGuidByteArray);
                classGuids[i] = typeInfoGuid;
                }
            }

            exportedCount = ReadUInt();
            uint dataOffsetCount = ReadUInt();

            for (int i = 0; i < dataOffsetCount; i++)
            {
                uint offset = ReadUInt();
                dataOffsets.Add(offset);

                long curPos = Position;
                Position = dataStartOffset + offset;

                instances.Add
                (
                    new EbxInstance
                    {
                        ClassRef = ReadUShort(),
                        Count = 1,
                        IsExported = (i < exportedCount)
                    }
                );

                Position = curPos;
            }

            uint pointerOffsetCount = ReadUInt();
            for (int i = 0; i < pointerOffsetCount; i++)
            {
                pointerOffsets.Add(ReadUInt());
            }

            uint resourceRefOffsetCount = ReadUInt();
            for (int i = 0; i < resourceRefOffsetCount; i++)
            {
                resourceRefOffsets.Add(ReadUInt());
            }

            uint importReferenceCount = ReadUInt();
            for (int i = 0; i < importReferenceCount; i++)
            {
                imports.Add
                (
                    new EbxImportReference
                    {
                        FileGuid = ReadGuid(),
                        ClassGuid = ReadGuid()
                    }
                );
            }

            uint importOffsetCount = ReadUInt();
            for (int i = 0; i < importOffsetCount; i++)
            {
                importOffsets.Add(ReadUInt());
            }

            uint typeInfoOffsetCount = ReadUInt();
            for (int i = 0; i < typeInfoOffsetCount; i++)
            {
                typeInfoOffsets.Add(ReadUInt());
            }

            arraysOffset = ReadUInt();
            boxedValuesOffset = ReadUInt();
            stringsOffset = ReadUInt() + dataStartOffset;

            if (Position != efixOffset + efixSize)
            {
                Position = efixOffset + efixSize;
            }

            // EBXX
            if (ReadUInt(Endian.Big) != (uint)RiffEbxSection.EBXX)
            {
                throw new InvalidDataException("Not valid EBXX chunk.");
            }
            uint ebxxSize = ReadUInt();
            long ebxxOffset = Position;
            arrayCount = ReadUInt();
            boxedValuesCount = ReadUInt();
			
            arrayPosition = Position;

            for (int i = 0; i < arrayCount; i++)
            {
                uint offset = ReadUInt();
                uint count = ReadUInt();
                uint hash = ReadUInt();
                ushort type = ReadUShort();
                ushort classRef = ReadUShort();

                arrays.Add
                (
                    new EbxArray
                    {
                        Offset = offset,
                        Count = count,
                        Hash = hash,
                        ClassRef = classRef
                    }
                );
            }
			
            boxedValuesPosition = Position;

            for (var i = 0; i < boxedValuesCount; i++)
            {
                uint offset = ReadUInt();
                uint count = ReadUInt();
                uint hash = ReadUInt();
                ushort type = ReadUShort();
                ushort classRef = ReadUShort();

                boxedValues.Add
                (
                    new EbxBoxedValue
                    {
                        Offset = offset,
                        Hash = hash,
                        Type = type,
                        ClassRef = classRef
                    }
                );
            }

            // return early if game has SharedTypeDescriptors
            // games without it will have reflection data stored directly in the EBX instead
            if (std != null)
            {
                Position = dataStartOffset;
                return;
            }

            if (Position != ebxxOffset + ebxxSize)
            {
                Position = ebxxOffset + ebxxSize;
            }

            // REFL
            if (ReadUInt(Endian.Big) != 0x5245464C)
            {
                throw new InvalidDataException("Not valid REFL chunk.");
            }
            uint reflSize = ReadUInt();

            uint numTypes = ReadUInt();
            classGuids.Clear();
            for (int i = 0; i < numTypes; i++)
            {
                classGuids.Add(ReadGuid());
                ReadUInt();
            }

            // skip ahead to string table
            uint numDescriptors = ReadUInt();
            long descriptorsPos = Position;
            Position += numDescriptors * 16;
            uint numFields = ReadUInt();
            long fieldsPos = Position;
            Position += numFields * 12;

            // don't know if these are important yet, doesn't seem like it though
            uint unkStructCount0 = ReadUInt();
            Position += unkStructCount0 * 12;
            uint unkStructCount1 = ReadUInt();
            Position += unkStructCount1 * 8;
            long stringTablePos = Position;

            Position = descriptorsPos;
            for (int i = 0; i < numDescriptors; i++)
            {
                EbxClass classType = new EbxClass();

                uint nameOffset = ReadUInt();
                classType.FieldIndex = (int)ReadUInt();
                classType.FieldCount = ReadUShort();
                classType.Type = (ushort)(ReadUShort() >> 1);
                classType.Size = ReadUShort();
                classType.Alignment = (byte)ReadUShort();
                classType.SecondSize = 0;

                long curPos = Position;
                Position = stringTablePos + nameOffset;
                classType.Name = ReadNullTerminatedString();
                Position = curPos;
                ClassTypes.Add(classType);
            }

            Position = fieldsPos;
            for (int i = 0; i < numFields; i++)
            {
                EbxField fieldType = new EbxField();

                uint nameOffset = ReadUInt();
                fieldType.DataOffset = ReadUInt();
                fieldType.Type = (ushort)(ReadUShort() >> 1);
                fieldType.ClassRef = ReadUShort();
                fieldType.SecondOffset = 0;

                long curPos = Position;
                Position = stringTablePos + nameOffset;
                fieldType.Name = ReadNullTerminatedString();
                Position = curPos;
                fieldTypes.Add(fieldType);
            }

            Position = dataStartOffset;
        }

        internal override void InternalReadObjects()
        {
            //EbxClass c = std.GetClass(classGuids[0]).Value;
            foreach (EbxInstance inst in instances)
            {
                Type objType = TypeLibrary.GetType(classGuids[inst.ClassRef]);
                for (int i = 0; i < inst.Count; i++)
                {
                    dynamic obj = TypeLibrary.CreateObject(objType);
                    if (obj == null && objType != null)
                    {
                        obj = Activator.CreateInstance(objType);
                    }
                    objects.Add(obj);
                    refCounts.Add(0);
                }
            }

            int typeId = 0;
            int index = 0;

            for (int i = 0; i < instances.Count; i++)
            {
                EbxInstance inst = instances[i];

                for (int j = 0; j < inst.Count; j++)
                {
                    dynamic obj = objects[typeId++];

                    // Skip processing if object couldn't be created (type not found)
                    if (obj == null)
                    {
                        index++;
                        continue;
                    }


                    EbxClass classType;
                    if (std != null)
                    {
                        Type objType = obj.GetType();
                        classType = GetClass(objType);
                    }
                    else
                    {
                        // need to use this when the EBX contains reflection data
                        classType = ClassTypes[inst.ClassRef];
                    }

                    if (i >= dataOffsets.Count)
                    {
                        throw new InvalidDataException(
                            $"RIFF EBX instance has no recorded data offset. " +
                            $"InstanceGroupIndex={i}, DataOffsetCount={dataOffsets.Count}");
                    }

                    long classPos = dataStartOffset + dataOffsets[i];
                    Position = classPos;

                    Guid instanceGuid = Guid.Empty;
                    if (inst.IsExported)
                    {
                        Position = classPos - 16;
                    instanceGuid = ReadGuid();
                    }

                    // Diagnostic guard for BF6 RIFF assets that resolve an instance-table
                    // entry to a generated struct instead of an EBX instance class.
                    // Do not silently skip this: the following operations require instance
                    // identity, and continuing could produce misleading XML.
                    Type runtimeType = obj.GetType();
                    MethodInfo setInstanceGuidMethod = runtimeType.GetMethod(
                        "SetInstanceGuid",
                        BindingFlags.Public | BindingFlags.Instance);
                    PropertyInfo instanceGuidProperty = runtimeType.GetProperty(
                        "__InstanceGuid",
                        BindingFlags.Public | BindingFlags.Instance);

                    if (setInstanceGuidMethod == null || instanceGuidProperty == null)
                    {
                        Guid typeGuid = inst.ClassRef < classGuids.Count
                            ? classGuids[inst.ClassRef]
                            : Guid.Empty;

                        // Dump the live SharedTypeDescriptor hierarchy and fields. This lets
                        // us compare what BF6 says the type is at runtime with what BF6SDK.dll
                        // generated for the same TypeInfo GUID.
                        System.Text.StringBuilder descriptorDump = new System.Text.StringBuilder();
                        try
                        {
                            EbxClass walkClass = classType;
                            HashSet<int> seenClassIndexes = new HashSet<int>();

                            for (int depth = 0;
                                 depth < 16 && seenClassIndexes.Add(walkClass.Index);
                                 depth++)
                            {
                                EbxSharedTypeDescriptors descriptorSource =
                                    (walkClass.SecondSize == 1 && patchStd != null)
                                        ? patchStd
                                        : std;

                                if (descriptorSource == null)
                                {
                                    descriptorDump.Append("DescriptorSource=null;");
                                    break;
                                }

                                Guid walkGuid = descriptorSource.GetGuid(walkClass) ?? Guid.Empty;

                                descriptorDump.AppendFormat(
                                    " Class[{0}]:Guid={1},Index={2},NameHash=0x{3:X8}," +
                                    "Flags=0x{4:X4},Type={5},Category={6},Alignment={7}," +
                                    "Size={8},FieldIndex={9},FieldCount={10},SecondSize={11};",
                                    depth,
                                    walkGuid,
                                    walkClass.Index,
                                    walkClass.NameHash,
                                    walkClass.Type,
                                    walkClass.DebugType,
                                    walkClass.DebugCategory,
                                    walkClass.Alignment,
                                    walkClass.Size,
                                    walkClass.FieldIndex,
                                    walkClass.FieldCount,
                                    walkClass.SecondSize);

                                EbxClass? parentClass = null;

                                for (int fieldIndex = 0;
                                     fieldIndex < walkClass.FieldCount;
                                     fieldIndex++)
                                {
                                    EbxField? fieldValue =
                                        descriptorSource.GetField(walkClass.FieldIndex + fieldIndex);

                                    if (!fieldValue.HasValue)
                                    {
                                        descriptorDump.AppendFormat(
                                            " Field[{0}]=missing;",
                                            fieldIndex);
                                        continue;
                                    }

                                    EbxField field = fieldValue.Value;
                                    Guid targetGuid =
                                        descriptorSource.GetGuid(field.ClassRef) ?? Guid.Empty;

                                    descriptorDump.AppendFormat(
                                        " Field[{0}]:NameHash=0x{1:X8},Flags=0x{2:X4}," +
                                        "Type={3},Category={4},Offset={5},ClassRef={6}," +
                                        "TargetGuid={7};",
                                        fieldIndex,
                                        field.NameHash,
                                        field.Type,
                                        field.DebugType,
                                        field.DebugCategory,
                                        field.DataOffset,
                                        field.ClassRef,
                                        targetGuid);

                                    if (field.DebugType == EbxFieldType.Inherited &&
                                        !parentClass.HasValue)
                                    {
                                        parentClass =
                                            descriptorSource.GetClass(field.ClassRef);
                                    }
                                }

                                if (!parentClass.HasValue)
                                {
                                    break;
                                }

                                walkClass = parentClass.Value;
                            }
                        }
                        catch (Exception descriptorException)
                        {
                            descriptorDump.Append(
                                " DescriptorDumpError=" +
                                descriptorException.GetType().FullName +
                                ":" +
                                descriptorException.Message);
                        }

                        throw new InvalidDataException(
                            $"RIFF EBX instance type has no instance identity API. " +
                            $"InstanceGroupIndex={i}, " +
                            $"InstanceWithinGroup={j}, " +
                            $"ObjectIndex={index}, " +
                            $"ClassRef={inst.ClassRef}, " +
                            $"TypeGuid={typeGuid}, " +
                            $"RuntimeType={runtimeType.FullName}, " +
                            $"ClassName={classType.Name}, " +
                            $"ClassFlags=0x{classType.Type:X4}, " +
                            $"DebugType={classType.DebugType}, " +
                            $"DebugCategory={classType.DebugCategory}, " +
                            $"Alignment={classType.Alignment}, " +
                            $"Size={classType.Size}, " +
                            $"IsExported={inst.IsExported}, " +
                            $"HasSetInstanceGuid={setInstanceGuidMethod != null}, " +
                            $"HasInstanceGuidProperty={instanceGuidProperty != null}, " +
                            $"DescriptorDump={descriptorDump}");
                    }

                    obj.SetInstanceGuid(new AssetClassGuid(instanceGuid, index++));

                    PushXmlOffset(obj.__InstanceGuid.ToString(), true);

                    try
                    {
                        ReadClass(classType, obj, classPos);
                    }
                    catch (InvalidDataException)
                    {
                        throw;
                    }
                    catch
                    {

                    }

                    Position = classPos + classType.Size;
                }
            }
        }

        internal override EbxClass GetClass(EbxClass? classType, int index)
        {
            EbxClass? newClassType = null;

            // for games without SharedTypeDescriptors
            if (std == null)
            {
                newClassType = ClassTypes[index];
                if (newClassType.HasValue)
                {
                    TypeLibrary.AddType(newClassType.Value.Name);
                }
                return newClassType.Value;
            }

            Guid? guid = null;

            if (!classType.HasValue && index < classGuids.Count)
            {
                guid = classGuids[index];
                newClassType = patchStd?.GetClass(guid.Value);
                if (!newClassType.HasValue)
                {
                    newClassType = std.GetClass(guid.Value);
                }
            }
            else
            {
                guid = std.GetGuid(index);

                if (classType.Value.SecondSize == 1)
                {
                    guid = patchStd.GetGuid(index);
                    newClassType = patchStd.GetClass(index);

                    if (newClassType == null)
                    {
                        newClassType = std.GetClass(guid.Value);
                    }
                }
                else
                {
                    newClassType = std.GetClass(index);
                }
            }

            if (newClassType.HasValue)
            {
                TypeLibrary.AddType(newClassType.Value.Name, guid);
            }

            return newClassType.Value;
        }

        internal override object ReadClass(EbxClass classType, object obj, long startOffset)
        {
            if (obj == null)
            {
                Position += classType.Size;
                Pad(classType.Alignment);
                return null;
            }
            Type objType = obj.GetType();

            for (int j = 0; j < classType.FieldCount; j++)
            {
                EbxField fieldType;
                PropertyInfo fieldProp;
                if (std != null)
                {
                    fieldType = GetField(classType, classType.FieldIndex + j);
                    fieldProp = GetProperty(objType, fieldType);
                }
                else
                {
                    // for games without SharedTypeDescriptors
                    fieldType = fieldTypes[classType.FieldIndex + j];
                    fieldProp = objType.GetProperty(fieldType.Name);
                }

                IsReferenceAttribute attr = (fieldProp != null)
                    ? fieldProp.GetCustomAttribute<IsReferenceAttribute>()
                    : null;

                if (fieldType.DebugType == EbxFieldType.Inherited)
                {
                    ReadClass(GetClass(classType, fieldType.ClassRef), obj, startOffset);
                }
                else
                {
                    if (fieldType.DebugType == EbxFieldType.ResourceRef
                        || fieldType.DebugType == EbxFieldType.TypeRef
                        || fieldType.DebugType == EbxFieldType.FileRef
                        || fieldType.DebugType == EbxFieldType.BoxedValueRef
                        || fieldType.DebugType == EbxFieldType.UInt64
                        || fieldType.DebugType == EbxFieldType.Int64
                        || fieldType.DebugType == EbxFieldType.Float64)
                    {
                        // Structure alignment
                        Pad(8);
                    }
                    else if (fieldType.DebugType == EbxFieldType.Array
                        || fieldType.DebugType == EbxFieldType.Pointer)
                    {
                        Pad(4);
                    }

                    // @temp
                    //if (fieldType.DebugType != EbxFieldType.Struct)
                    //{
                    //    if ((Position - startOffset) != fieldType.DataOffset)
                    //        Console.WriteLine("Offset misalignment: " + fieldType.DebugType);
                    //}

                    Position = fieldType.DataOffset + startOffset;

                    if (fieldType.DebugCategory == EbxFieldCategory.ArrayType)
                    {
                        if (fieldProp != null) { PushXmlOffset($"_{fieldProp.Name}"); }
						long arrayPos = Position;
                        int arrayOffset = ReadInt();
                        uint arrayOffsetHigh = ReadUInt();
                        Position -= 4;
                        uint resolvedArrayOffset = checked((uint)(Position - 4 - dataStartOffset + arrayOffset));
                        bool isEmptyArray = arrayOffset == 0 || resolvedArrayOffset == arraysOffset + 0x10;
                        int arrayIndex = isEmptyArray
                            ? -1
                            : arrays.FindIndex(a => a.Offset == resolvedArrayOffset);

                        if (!isEmptyArray && arrayIndex < 0)
                        {
                            uint? nearestLowerOffset = null;
                            uint? nearestUpperOffset = null;
                            uint fieldDataOffset = checked((uint)(arrayPos - dataStartOffset));
                            uint? nearestLowerPointerOffset = null;
                            uint? nearestUpperPointerOffset = null;
                            uint objectStartOffset = checked((uint)(startOffset - dataStartOffset));
                            uint? nearestLowerObjectOffset = null;
                            uint? nearestUpperObjectOffset = null;
                            foreach (EbxArray candidate in arrays)
                            {
                                if (candidate.Offset < resolvedArrayOffset &&
                                    (!nearestLowerOffset.HasValue || candidate.Offset > nearestLowerOffset.Value))
                                {
                                    nearestLowerOffset = candidate.Offset;
                                }
                                else if (candidate.Offset > resolvedArrayOffset &&
                                    (!nearestUpperOffset.HasValue || candidate.Offset < nearestUpperOffset.Value))
                                {
                                    nearestUpperOffset = candidate.Offset;
                                }
                            }
                            foreach (uint candidate in pointerOffsets)
                            {
                                if (candidate < fieldDataOffset &&
                                    (!nearestLowerPointerOffset.HasValue || candidate > nearestLowerPointerOffset.Value))
                                {
                                    nearestLowerPointerOffset = candidate;
                                }
                                else if (candidate > fieldDataOffset &&
                                    (!nearestUpperPointerOffset.HasValue || candidate < nearestUpperPointerOffset.Value))
                                {
                                    nearestUpperPointerOffset = candidate;
                                }
                            }
                            foreach (uint candidate in dataOffsets)
                            {
                                if (candidate < objectStartOffset &&
                                    (!nearestLowerObjectOffset.HasValue || candidate > nearestLowerObjectOffset.Value))
                                {
                                    nearestLowerObjectOffset = candidate;
                                }
                                else if (candidate > objectStartOffset &&
                                    (!nearestUpperObjectOffset.HasValue || candidate < nearestUpperObjectOffset.Value))
                                {
                                    nearestUpperObjectOffset = candidate;
                                }
                            }

                            throw new InvalidDataException(
                                $"RIFF EBX array reference was not found. " +
                                $"ClassIndex={classType.Index}, " +
                                $"ClassNameHash=0x{classType.NameHash:X8}, " +
                                $"FieldNameHash=0x{fieldType.NameHash:X8}, " +
                                $"FieldOffset={fieldType.DataOffset}, " +
                                $"RelativeArrayOffset={arrayOffset}, " +
                                $"RelativeArrayOffsetHigh=0x{arrayOffsetHigh:X8}, " +
                                $"ResolvedArrayOffset={resolvedArrayOffset}, " +
                                $"ObjectStartOffset={objectStartOffset}, " +
                                $"IsRecordedObjectOffset={dataOffsets.Contains(objectStartOffset)}, " +
                                $"NearestLowerObjectOffset={nearestLowerObjectOffset?.ToString() ?? "none"}, " +
                                $"NearestUpperObjectOffset={nearestUpperObjectOffset?.ToString() ?? "none"}, " +
                                $"FieldDataOffset={fieldDataOffset}, " +
                                $"IsPointerFixup={pointerOffsets.Contains(fieldDataOffset)}, " +
                                $"IsImportFixup={importOffsets.Contains(fieldDataOffset)}, " +
                                $"IsResourceRefFixup={resourceRefOffsets.Contains(fieldDataOffset)}, " +
                                $"IsTypeInfoFixup={typeInfoOffsets.Contains(fieldDataOffset)}, " +
                                $"DecodedImportIndex={((arrayOffset & 1) == 1 ? (arrayOffset >> 1).ToString() : "none")}, " +
                                $"ImportCount={imports.Count}, " +
                                $"NearestLowerPointerOffset={nearestLowerPointerOffset?.ToString() ?? "none"}, " +
                                $"NearestUpperPointerOffset={nearestUpperPointerOffset?.ToString() ?? "none"}, " +
                                $"ArraysDataOffset={arraysOffset}, " +
                                $"BoxedValuesDataOffset={boxedValuesOffset}, " +
                                $"StringsDataOffset={stringsOffset - dataStartOffset}, " +
                                $"ArrayTableCount={arrays.Count}, " +
                                $"NearestLowerOffset={nearestLowerOffset?.ToString() ?? "none"}, " +
                                $"NearestUpperOffset={nearestUpperOffset?.ToString() ?? "none"}");
                        }

                        EbxArray array = isEmptyArray
                            ? new EbxArray { Offset = resolvedArrayOffset, Count = 0 }
                            : arrays[arrayIndex];
                        uint count = array.Count;
                        Position = dataStartOffset + array.Offset;

                        // Corrupt or mismatched descriptor metadata can interpret unrelated
                        // bytes as an array header. Fail closed instead of spending minutes
                        // iterating a fabricated element count and producing misleading data.
                        const uint MaxReasonableArrayElements = 100000;
                        if (count > MaxReasonableArrayElements)
                        {
                            throw new InvalidDataException(
                                $"RIFF EBX array count is invalid. " +
                                $"ClassIndex={classType.Index}, " +
                                $"ClassNameHash=0x{classType.NameHash:X8}, " +
                                $"FieldNameHash=0x{fieldType.NameHash:X8}, " +
                                $"FieldOffset={fieldType.DataOffset}, " +
                                $"ArrayOffset={array.Offset}, " +
                                $"Count={count}");
                        }

                        for (uint i = 0; i < count; i++)
                        {
                            if (fieldProp != null) { PushXmlOffset($"_{i}"); }
							object value = ReadField(classType, fieldType.DebugType, fieldType.ClassRef, (attr != null));
                            if (fieldProp != null) { PopXmlOffset(); }
							if (fieldProp != null)
                            {
                                try { fieldProp.GetValue(obj).GetType().GetMethod("Add").Invoke(fieldProp.GetValue(obj), new object[] { value }); }
                                catch (Exception) { }
                            }
                            if (fieldType.DebugType == EbxFieldType.Pointer || fieldType.DebugType == EbxFieldType.CString)
                            {
                                Pad(8);
                            }
                        }
                        Position = arrayPos;
                    }
                    else
                    {
                        if (fieldProp != null) { PushXmlOffset($"_{fieldProp.Name}"); }
						object value = ReadField(classType, fieldType.DebugType, fieldType.ClassRef, (attr != null));
                        if (fieldProp != null) { PopXmlOffset(); }
						if (fieldProp != null)
                        {
                            try { fieldProp.SetValue(obj, value); }
                            catch (Exception) { }
                        }
                    }
                }
            }

            Position = startOffset + classType.Size;

            Pad(classType.Alignment);

            return null;
        }

        internal override object ReadClass(EbxClassMetaAttribute classMeta, object obj, Type objType, long startOffset)
        {
            if (obj == null)
            {
                Position += classMeta.Size;
                while (Position % classMeta.Alignment != 0)
                    Position++;
                return null;
            }

            if (objType.BaseType != typeof(object))
            {
                ReadClass(objType.BaseType.GetCustomAttribute<EbxClassMetaAttribute>(), obj, objType.BaseType, startOffset);
            }

            PropertyInfo[] pis = objType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            foreach (PropertyInfo pi in pis)
            {
                if (pi.GetCustomAttribute<IsTransientAttribute>() != null)
                    continue;

                IsReferenceAttribute attr = pi.GetCustomAttribute<IsReferenceAttribute>();
                EbxFieldMetaAttribute fieldMeta = pi.GetCustomAttribute<EbxFieldMetaAttribute>();

                Position = startOffset + fieldMeta.Offset;
                if (fieldMeta.Type == EbxFieldType.Array)
                {
                    int arrayOffset = ReadInt();


                    EbxArray array = arrays.Find(a => a.Offset == Position - 4 - dataStartOffset + arrayOffset);

                    long arrayPos = Position;
                    Position = array.Offset + dataStartOffset;

                    // @temp: since constructors can add elements to an array, need to clear
                    //        before attempting to read in new elements

                    pi?.GetValue(obj).GetType().GetMethod("Clear").Invoke(pi.GetValue(obj), new object[] { });

                    // read in array elements
                    for (int i = 0; i < array.Count; i++)
                    {
                        object value = ReadField(fieldMeta.ArrayType, fieldMeta.BaseType, (attr != null));
                        pi?.GetValue(obj).GetType().GetMethod("Add").Invoke(pi.GetValue(obj), new object[] { value });
                    }
                    Position = arrayPos;
                }
                else
                {
                    object value = ReadField(fieldMeta.Type, pi.PropertyType, (attr != null));
                    pi?.SetValue(obj, value);
                }
            }

            while (Position - startOffset != classMeta.Size)
                Position++;

            return null;
        }

        internal bool IsArray(ushort fieldType)
        {
            return (fieldType & 0xF) == 4;
        }

        internal override string ReadString(uint offset)
        {
            if (offset == uint.MaxValue)
            {
                return string.Empty;
            }

            long pos = Position;
            Position += offset - 4;

            string retStr = ReadNullTerminatedString();
            Position = pos;

            return retStr;
        }

        internal override TypeRef ReadTypeRef()
        {
            uint type = ReadUInt();
            Position += 4;
            if (type == 0)
            {
                return new TypeRef();
            }

            // (always?) primitive type
            if ((type & 0x80000000) != 0)
            {
                type &= ~0x80000000;
                EbxFieldType valuetype = (EbxFieldType)((type >> 5) & 0x1F);
                return new TypeRef(valuetype.ToString());
            }
            else
            {
                int classRef = (int)(type >> 2);
                int unkVal = (int)(type & 3);
                Guid? classGuid = classGuids[classRef];
                if (classGuid.HasValue)
                {
                    return new TypeRef(classGuid.Value);
                }
                else
                {
                    return new TypeRef();
                }
            }
        }

        internal override PointerRef ReadPointerRef(bool dontRefCount)
        {
            int index = ReadInt();

            if (index == 0)
            {
                return new PointerRef();
            }
            else if ((index & 1) == 1)
            {
                return new PointerRef(imports[index >> 1]);
            }
            else
            {
                long pointerDataOffset = Position - 4 + index - dataStartOffset;
                int dataOffset = dataOffsets.IndexOf((uint)pointerDataOffset);

                if (!dontRefCount)
                {
                    refCounts[dataOffset]++;
                }

                return new PointerRef(objects[dataOffset]);
            }
        }

        internal override BoxedValueRef ReadBoxedValueRef()
        {
            uint type = ReadUInt();
            Position += 4;
            long valueOffset = ReadLong();
            long curPos = Position;
            try
            {
                if (type == 0)
                {
                    return new BoxedValueRef();
                }

                if ((type & 0x80000000) != 0)
                {
                    type &= ~0x80000000;
                }

                long offsetToLookup = Position - 8 + valueOffset - dataStartOffset;

                int boxedValueIndex = boxedValues.FindIndex(boxVal => boxVal.Offset == offsetToLookup);
                if (boxedValueIndex == -1)
                {
                    return new BoxedValueRef();
                }

                EbxBoxedValue boxedValue = boxedValues[boxedValueIndex];
                EbxFieldType subType = EbxFieldType.Inherited;
                EbxFieldType boxedValuetype = (EbxFieldType)((boxedValue.Type >> 5) & 0x1F);
                EbxFieldCategory boxedValuecategory = (EbxFieldCategory)((boxedValue.Type >> 1) & 0xF);

                // used when there isn't a type mask (0x80000000)
                int classRef = (int)(type >> 2);
                int unkVal = (int)(type & 3);

                Position = offsetToLookup + dataStartOffset;
                object value = null;

                if (boxedValuecategory == EbxFieldCategory.ArrayType)
                {
                    int arrValueOffset = ReadInt();
                    Position += arrValueOffset - 8;
                    uint arrayCount = ReadUInt();

                    int sizeOfStruct = 0;

                    if (boxedValue.ClassRef != ushort.MaxValue)
                    {
                        EbxClass arrayType = GetClass(null, boxedValue.ClassRef);
                        sizeOfStruct = arrayType.Size;

                        EbxField arrayField = GetField(arrayType, arrayType.FieldIndex);
                        value = Activator.CreateInstance(typeof(List<>).MakeGenericType(GetTypeFromEbxField(arrayField)));

                        long startingPosition = Position;

                        for (var i = 0; i < arrayCount; i++)
                        {
                            // If array of structs, align to the next struct size. Not all structs take up their size (because why would they??)
                            if (sizeOfStruct > 0)
                                Position = startingPosition + (sizeOfStruct * i);

                            object subValue = ReadField(arrayType, arrayField.DebugType, arrayField.ClassRef, false);
                            value.GetType().GetMethod("Add").Invoke(value, new object[] { subValue });
                        }
                        subType = arrayField.DebugType;
                    }
                    else
                    {
                        subType = boxedValuetype;
                    }
                }
                else
                {
                    value = ReadField(null, boxedValuetype, boxedValue.ClassRef);
                    Type objType = value.GetType();
                    EbxClassMetaAttribute cta = objType.GetCustomAttribute<EbxClassMetaAttribute>();
                    if (boxedValuetype == EbxFieldType.Enum)
                    {
                        object tmpValue = value;
                        EbxClass enumClass = GetClass(null, boxedValue.ClassRef);
                        value = Enum.Parse(GetType(enumClass), tmpValue.ToString());
                    }
                }
                
                return new BoxedValueRef(value, boxedValuetype, subType, boxedValuecategory);
            }
            finally
            {
                Position = curPos;
            }
        }
    }
}
