using System.Text;

namespace Sereinwhile.Prompts;

// Loads every catalogued module from the trusted root. It reads only the English
// runtime, the manifest and (for structured modules) the draft schema; the Chinese
// reference named by the manifest is never opened. Every path is fixed, confined to
// the root, and checked for links at the root and at each directory segment before
// any file is read, so a linked directory cannot redirect a read elsewhere.
internal sealed class PromptFileLoader
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly char[] PathSeparators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };

    private readonly string _root;
    private readonly string _rootPrefix;
    private readonly List<string> _readFiles = new();

    public PromptFileLoader(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("A trusted prompt root is required.", nameof(root));
        }

        // A trailing separator is dropped so "<root>" and "<root>/" produce the same
        // prefix comparison and the same segment walk; a drive or share root is kept.
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _rootPrefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
    }

    public IReadOnlyList<string> ReadFiles => _readFiles;

    public IReadOnlyList<PromptModule> LoadAll()
    {
        var modules = new List<PromptModule>(TrustedCatalog.Entries.Count);
        foreach (CatalogEntry entry in TrustedCatalog.Entries)
        {
            modules.Add(LoadOne(entry));
        }

        return modules;
    }

    private PromptModule LoadOne(CatalogEntry entry)
    {
        string directory = ResolveDirectory(entry.RelativeDirectory);

        string manifestText = ReadFile(directory, TrustedCatalog.ManifestFileName);
        PromptManifest manifest = ManifestParser.Parse(manifestText, entry.RelativeDirectory);

        if (!string.Equals(manifest.Id, entry.Id, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest id '{manifest.Id}' does not match catalog id '{entry.Id}'.");
        }

        string catalogMode = entry.Mode == OutputMode.Structured ? "structured" : "instruction-layer";
        if (!string.Equals(manifest.OutputMode, catalogMode, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Manifest outputMode '{manifest.OutputMode}' conflicts with catalog mode '{catalogMode}' for '{entry.Id}'.");
        }

        string promptText = ReadFile(directory, manifest.Runtime);
        PromptValidator.Validate(promptText, manifest, entry.RelativeDirectory);

        string? schemaJson = null;
        if (entry.Mode == OutputMode.Structured)
        {
            if (manifest.OutputSchema is null)
            {
                throw new InvalidDataException($"Structured module '{entry.Id}' is missing an output schema.");
            }

            schemaJson = ReadFile(directory, manifest.OutputSchema);
            OutputSchema.ValidateSchema(schemaJson);
        }

        return new PromptModule(entry, manifest, promptText, schemaJson);
    }

    private string ResolveDirectory(string relativeDirectory)
    {
        string full = Path.GetFullPath(Path.Combine(_root, relativeDirectory));

        bool withinRoot = string.Equals(full, _root, StringComparison.Ordinal)
            || full.StartsWith(_rootPrefix, StringComparison.Ordinal);
        if (!withinRoot)
        {
            throw new InvalidDataException($"Directory escapes repository root: '{relativeDirectory}'.");
        }

        if (!Directory.Exists(full))
        {
            throw new InvalidDataException($"Directory not found: '{relativeDirectory}'.");
        }

        RejectLinkedSegments(full, relativeDirectory);
        return full;
    }

    // A link at the root or at any intermediate segment can redirect a later read
    // outside the reviewed tree, so every segment is checked, not only the final
    // directory. The check runs before the manifest is opened.
    private void RejectLinkedSegments(string full, string relativeDirectory)
    {
        if (HasReparsePoint(_root))
        {
            throw new InvalidDataException($"Directory is a link: '{relativeDirectory}'.");
        }

        string current = _root;
        foreach (string segment in Path.GetRelativePath(_root, full).Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (HasReparsePoint(current))
            {
                throw new InvalidDataException($"Directory is a link: '{relativeDirectory}'.");
            }
        }
    }

    private string ReadFile(string directory, string fileName)
    {
        string path = Path.Combine(directory, fileName);
        if (HasReparsePoint(path))
        {
            throw new InvalidDataException($"File is a link: '{fileName}'.");
        }

        if (!File.Exists(path))
        {
            throw new InvalidDataException($"File not found: '{fileName}'.");
        }

        byte[] bytes = File.ReadAllBytes(path);
        _readFiles.Add(path);

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"File '{fileName}' is not valid UTF-8.", ex);
        }
    }

    private static bool HasReparsePoint(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }
}
