namespace lumibelle.Services.Shots;

public static class H3Ref2VaBase
{
    public const string BaseFile = "minimax_h3_ref2va_pruned_int8_convrot.safetensors";
    public const string BaseHash = "9255F52B6677845AD238F20DFAAFA94727053694127AB7F255C048F0F9365779";
    private static bool Named(string file, string expected) => Path.GetFileName(file.Replace('\\', '/')).Equals(expected, StringComparison.OrdinalIgnoreCase);
    public static bool IsBase(string file) => Named(file, BaseFile);
}
