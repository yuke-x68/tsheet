namespace Tsheet.Cli;

/// <summary>A minimal command-line splitter for one command's argument list: bare flags
/// (<c>--check</c>), <c>name value</c> options (<c>-o out.xlsx</c>), and everything else treated
/// as positional. Deliberately not a general parsing framework -- every task006a command has at
/// most one positional argument and a couple of options, so this is all that is needed.
///
/// task016 B: an option can be given more than once (<c>--key</c> / <c>--header-row</c>, for
/// per-sheet overrides). Every occurrence is kept, in order -- <see cref="GetOption"/> (unchanged
/// for every other, single-value option) returns the *last* one, matching the usual CLI
/// convention that a later flag overrides an earlier one of the same name.</summary>
internal sealed class ArgParser
{
    private readonly List<string> _positionals;
    private readonly HashSet<string> _flags;
    private readonly Dictionary<string, List<string>> _options;

    private ArgParser(List<string> positionals, HashSet<string> flags, Dictionary<string, List<string>> options)
    {
        _positionals = positionals;
        _flags = flags;
        _options = options;
    }

    public static ArgParser Parse(string[] args, string[] flags, string[] options)
    {
        var positionals = new List<string>();
        var setFlags = new HashSet<string>();
        var optValues = new Dictionary<string, List<string>>();

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (Array.IndexOf(flags, a) >= 0)
            {
                setFlags.Add(a);
                continue;
            }
            if (Array.IndexOf(options, a) >= 0)
            {
                if (i + 1 >= args.Length)
                {
                    throw new CliUsageException($"option '{a}' requires a value.");
                }
                if (!optValues.TryGetValue(a, out List<string>? values))
                {
                    values = new List<string>();
                    optValues[a] = values;
                }
                values.Add(args[++i]);
                continue;
            }
            positionals.Add(a);
        }

        return new ArgParser(positionals, setFlags, optValues);
    }

    public bool HasFlag(string name) => _flags.Contains(name);

    public string? GetOption(string name) =>
        _options.TryGetValue(name, out List<string>? v) ? v[^1] : null;

    /// <summary>Every value given for <paramref name="name"/>, in the order given on the command
    /// line (empty if never given) -- task016 B's repeatable <c>--key</c> / <c>--header-row</c>.</summary>
    public IReadOnlyList<string> GetOptions(string name) =>
        _options.TryGetValue(name, out List<string>? v) ? v : Array.Empty<string>();

    public string RequireOnePositional(string usage) => RequirePositionals(1, usage)[0];

    /// <summary>Like <see cref="RequireOnePositional"/> but for a command with a fixed number of
    /// positional arguments greater than one (task006b's <c>diff</c> and <c>merge</c>).</summary>
    public IReadOnlyList<string> RequirePositionals(int count, string usage)
    {
        if (_positionals.Count < count)
        {
            throw new CliUsageException(usage);
        }
        if (_positionals.Count > count)
        {
            throw new CliUsageException($"unexpected argument '{_positionals[count]}'. {usage}");
        }
        return _positionals;
    }
}
