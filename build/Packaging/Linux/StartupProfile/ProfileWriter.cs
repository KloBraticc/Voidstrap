using Mono.Cecil;
using Mono.Cecil.Cil;

namespace StartupProfile;

internal sealed class ProfileWriter
{
	private const string CoreLibrary = "System.Private.CoreLib";
	private const string SharedGenericType = "System.__Canon";

	private static readonly Dictionary<string, string> Primitives = new()
	{
		["bool"] = "System.Boolean",
		["char"] = "System.Char",
		["byte"] = "System.Byte",
		["sbyte"] = "System.SByte",
		["short"] = "System.Int16",
		["ushort"] = "System.UInt16",
		["int"] = "System.Int32",
		["uint"] = "System.UInt32",
		["long"] = "System.Int64",
		["ulong"] = "System.UInt64",
		["float"] = "System.Single",
		["double"] = "System.Double",
		["nint"] = "System.IntPtr",
		["nuint"] = "System.UIntPtr"
	};

	private readonly Dictionary<string, List<TypeDefinition>> _types = [];
	private readonly SortedDictionary<string, List<MethodReference>> _groups = new(StringComparer.Ordinal);
	private readonly ModuleDefinition _module;
	private readonly TypeReference _sharedGenericType;

	public int Count => _groups.Values.Sum(methods => methods.Count);

	public ProfileWriter(string programDirectory, string name)
	{
		DefaultAssemblyResolver resolver = new();
		resolver.AddSearchDirectory(programDirectory);
		foreach (string file in Directory.EnumerateFiles(programDirectory, "*.dll").Order(StringComparer.Ordinal))
		{
			try
			{
				AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = resolver });
				foreach (TypeDefinition type in assembly.MainModule.GetTypes())
				{
					string typeName = type.FullName.Replace('/', '+');
					if (!_types.TryGetValue(typeName, out List<TypeDefinition>? definitions))
						_types[typeName] = definitions = [];
					definitions.Add(type);
				}
			}
			catch (BadImageFormatException) { }
		}
		_module = ModuleDefinition.CreateModule(name, new ModuleParameters { Kind = ModuleKind.Dll, AssemblyResolver = resolver });
		AssemblyNameReference sharedScope = new("System.Private.Canon", new Version(0, 0, 0, 0));
		_module.AssemblyReferences.Add(sharedScope);
		_sharedGenericType = new TypeReference("System", "__Canon", _module, sharedScope);
	}

	public bool Add(JitMethod method)
	{
		bool found = false;
		foreach (TypeDefinition owner in _types.GetValueOrDefault(method.Owner.Name, []))
		{
			if (owner.GenericParameters.Count != method.Owner.Arguments.Count)
				continue;
			foreach (MethodDefinition candidate in owner.Methods.Where(candidate => Matches(candidate, method)))
				found |= Add(owner, candidate, method);
		}
		return found;
	}

	public void Write(string path)
	{
		MethodDefinition index = AddGlobalMethod("AssemblyDictionary");
		ILProcessor indexCode = index.Body.GetILProcessor();
		int number = 0;
		foreach ((string assemblies, List<MethodReference> methods) in _groups)
		{
			MethodDefinition group = AddGlobalMethod("Assemblies_" + number++ + "_" + assemblies);
			ILProcessor groupCode = group.Body.GetILProcessor();
			foreach (MethodReference method in methods)
			{
				groupCode.Emit(OpCodes.Ldtoken, method);
				groupCode.Emit(OpCodes.Pop);
			}
			groupCode.Emit(OpCodes.Ret);
			indexCode.Emit(OpCodes.Ldstr, assemblies);
			indexCode.Emit(OpCodes.Ldtoken, group);
			indexCode.Emit(OpCodes.Pop);
		}
		indexCode.Emit(OpCodes.Ret);
		_module.Write(path);
	}

	private bool Add(TypeDefinition owner, MethodDefinition definition, JitMethod method)
	{
		SortedSet<string> assemblies = new(StringComparer.Ordinal);
		List<TypeReference?> ownerArguments = method.Owner.Arguments.ConvertAll(argument => Import(argument, assemblies));
		List<TypeReference?> methodArguments = method.Arguments.ConvertAll(argument => Import(argument, assemblies));
		if (ownerArguments.Contains(null) || methodArguments.Contains(null))
			return false;
		MethodReference reference = _module.ImportReference(definition);
		if (ownerArguments.Count > 0)
			reference.DeclaringType = Instantiate(new GenericInstanceType(_module.ImportReference(owner)), ownerArguments);
		if (methodArguments.Count > 0)
			reference = Instantiate(new GenericInstanceMethod(reference), methodArguments);
		string home = owner.Module.Assembly.Name.Name;
		assemblies.Remove(home);
		string key = home + ";" + string.Concat(assemblies.Select(assembly => assembly + ";"));
		if (!_groups.TryGetValue(key, out List<MethodReference>? methods))
			_groups[key] = methods = [];
		methods.Add(reference);
		return true;
	}

	private TypeReference? Import(JitType type, SortedSet<string> assemblies)
	{
		TypeReference? result = _sharedGenericType;
		if (type.Name != SharedGenericType)
		{
			TypeDefinition? definition = _types
				.GetValueOrDefault(Primitives.GetValueOrDefault(type.Name, type.Name), [])
				.Find(candidate => candidate.GenericParameters.Count == type.Arguments.Count);
			List<TypeReference?> arguments = type.Arguments.ConvertAll(argument => Import(argument, assemblies));
			if (definition is null || arguments.Contains(null))
				return null;
			assemblies.Add(definition.Module.Assembly.Name.Name);
			result = _module.ImportReference(definition);
			if (arguments.Count > 0)
				result = Instantiate(new GenericInstanceType(result), arguments);
		}
		foreach (int rank in type.ArrayRanks)
			result = rank == 1 ? new ArrayType(result) : new ArrayType(result, rank);
		return result;
	}

	private MethodDefinition AddGlobalMethod(string name)
	{
		TypeDefinition core = _types["System.Void"].First(type => type.Module.Assembly.Name.Name == CoreLibrary);
		MethodDefinition method = new(name, MethodAttributes.Public | MethodAttributes.Static, _module.ImportReference(core));
		_module.Types.First(type => type.Name == "<Module>").Methods.Add(method);
		return method;
	}

	private static T Instantiate<T>(T generic, List<TypeReference?> arguments)
		where T : IGenericInstance
	{
		foreach (TypeReference? argument in arguments)
			generic.GenericArguments.Add(argument);
		return generic;
	}

	private static bool Matches(MethodDefinition candidate, JitMethod method)
	{
		return candidate.Name == method.Name
			&& candidate.GenericParameters.Count == method.Arguments.Count
			&& candidate.Parameters.Count == method.Parameters.Count
			&& candidate.Parameters.Zip(method.Parameters).All(pair => Matches(pair.First.ParameterType, pair.Second));
	}

	private static bool Matches(TypeReference type, JitType name)
	{
		switch (type)
		{
			case IModifierType modified:
				return Matches(modified.ElementType, name);
			case ByReferenceType:
				return name.Name == "byref";
			case PointerType or FunctionPointerType:
				return name.Name == "ptr";
			case GenericParameter:
				return true;
			case ArrayType array:
				return name.ArrayRanks.Count > 0 && Matches(array.ElementType, name with { ArrayRanks = name.ArrayRanks[..^1] });
		}
		if (name.ArrayRanks.Count > 0)
			return false;
		string typeName = type.GetElementType().FullName.Replace('/', '+');
		string expected = Primitives.GetValueOrDefault(name.Name, name.Name);
		if (typeName != expected)
			return Primitives.ContainsKey(name.Name) && EnumStorage(type) == expected;
		return type is not GenericInstanceType generic
			|| generic.GenericArguments.Count == name.Arguments.Count
				&& generic.GenericArguments.Zip(name.Arguments).All(pair =>
					pair.First.ContainsGenericParameter || pair.Second.Name == SharedGenericType || Matches(pair.First, pair.Second));
	}

	private static string? EnumStorage(TypeReference type)
	{
		try
		{
			return type.Resolve() is { IsEnum: true } definition ? definition.Fields.First(field => !field.IsStatic).FieldType.FullName : null;
		}
		catch (AssemblyResolutionException)
		{
			return null;
		}
	}
}
