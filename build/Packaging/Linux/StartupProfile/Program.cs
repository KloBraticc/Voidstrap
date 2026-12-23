using StartupProfile;

if (args.Length < 3)
{
	Console.Error.WriteLine("Usage: StartupProfile <unpacked program directory> <profile to write> <compiled method list>...");
	return 1;
}

string target = Path.GetFullPath(args[1]);
ProfileWriter profile = new(Path.GetFullPath(args[0]), Path.GetFileNameWithoutExtension(target));
int unknown = 0;
foreach (JitMethod method in args.Skip(2).SelectMany(File.ReadLines).Distinct().Select(JitMethod.Parse).OfType<JitMethod>().DistinctBy(method => method.Text))
{
	if (!profile.Add(method))
		unknown++;
}
profile.Write(target);
Console.WriteLine($"Wrote {profile.Count} methods to {target}, {unknown} were not found");
return 0;
