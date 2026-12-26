using MementoMori.Ortega.Share.Master.Data;

namespace MementoMori.Api.Reroll;

public sealed class RerollOptions
{
    public const int AuthBaseMinDelayMs = 2500;
    public const int DefaultDelayMs = 250;
    public const int DefaultJitterMs = 50;
    public const long DefaultWorldId = 5012;
    public const string DefaultTargetSpec = "Florence:3,Merlyn:1";
    public const int DefaultMaxConsecutive403 = 5;
    public const int DefaultMaxConsecutiveErrors = 10;

    public long WorldId { get; private set; } = DefaultWorldId;
    public int DelayMs { get; private set; } = DefaultDelayMs;
    public int JitterMs { get; private set; } = DefaultJitterMs;
    public string TargetSpec { get; private set; } = DefaultTargetSpec;
    public string? NearMissSpec { get; private set; }
    public int MaxAttempts { get; private set; }
    public int Concurrency { get; private set; } = 1;
    public int MaxConsecutive403 { get; private set; } = DefaultMaxConsecutive403;
    public int MaxConsecutiveErrors { get; private set; } = DefaultMaxConsecutiveErrors;
    public bool TestLink { get; private set; }
    public string? OutputPath { get; private set; }
    public bool ShowHelp { get; private set; }

    public static RerollOptions Create(
        long worldId = DefaultWorldId,
        int delayMs = DefaultDelayMs,
        int jitterMs = DefaultJitterMs,
        string targetSpec = DefaultTargetSpec,
        string? nearMissSpec = null,
        int maxAttempts = 0,
        int concurrency = 1,
        int maxConsecutive403 = DefaultMaxConsecutive403,
        int maxConsecutiveErrors = DefaultMaxConsecutiveErrors,
        bool testLink = false,
        string? outputPath = null)
    {
        if (worldId <= 0) throw new ArgumentException("WorldId must be positive");
        if (delayMs < 0) throw new ArgumentException("DelayMs must be >= 0");
        if (string.IsNullOrWhiteSpace(targetSpec)) throw new ArgumentException("TargetSpec cannot be empty");
        if (maxAttempts < 0) throw new ArgumentException("MaxAttempts must be >= 0");
        if (concurrency < 1) throw new ArgumentException("Concurrency must be >= 1");
        if (maxConsecutive403 < 0) throw new ArgumentException("MaxConsecutive403 must be >= 0");
        if (maxConsecutiveErrors < 0) throw new ArgumentException("MaxConsecutiveErrors must be >= 0");

        return new RerollOptions
        {
            WorldId = worldId,
            DelayMs = delayMs,
            JitterMs = Math.Max(0, jitterMs),
            TargetSpec = targetSpec.Trim(),
            NearMissSpec = string.IsNullOrWhiteSpace(nearMissSpec) ? null : nearMissSpec.Trim(),
            MaxAttempts = maxAttempts,
            Concurrency = concurrency,
            MaxConsecutive403 = maxConsecutive403,
            MaxConsecutiveErrors = maxConsecutiveErrors,
            TestLink = testLink,
            OutputPath = string.IsNullOrWhiteSpace(outputPath) ? null : outputPath.Trim()
        };
    }

    public static RerollOptions Parse(string[] args)
    {
        var opts = new RerollOptions();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--reroll") continue;

            if (arg is "--help" or "-h")
            {
                opts.ShowHelp = true;
                return opts;
            }

            string key;
            string? inlineValue = null;
            var eqIdx = arg.IndexOf('=');
            if (eqIdx > 0)
            {
                key = arg[..eqIdx];
                inlineValue = arg[(eqIdx + 1)..];
            }
            else
            {
                key = arg;
            }

            string ReadValue()
            {
                if (inlineValue != null) return inlineValue;
                if (i + 1 >= args.Length)
                    throw new ArgumentException($"Missing value for option {key}");
                return args[++i];
            }

            switch (key)
            {
                case "--world":
                    opts.WorldId = ParseLong(key, ReadValue());
                    if (opts.WorldId <= 0) throw new ArgumentException("--world must be positive");
                    break;
                case "--delay-ms":
                    opts.DelayMs = ParseInt(key, ReadValue());
                    if (opts.DelayMs < 0)
                        throw new ArgumentException("--delay-ms must be >= 0");
                    break;
                case "--jitter-ms":
                    opts.JitterMs = Math.Max(0, ParseInt(key, ReadValue()));
                    break;
                case "--target":
                    opts.TargetSpec = ReadValue();
                    if (string.IsNullOrWhiteSpace(opts.TargetSpec))
                        throw new ArgumentException("--target cannot be empty");
                    break;
                case "--near-miss":
                    opts.NearMissSpec = ReadValue();
                    break;
                case "--max-attempts":
                    opts.MaxAttempts = ParseInt(key, ReadValue());
                    if (opts.MaxAttempts < 0)
                        throw new ArgumentException("--max-attempts must be >= 0");
                    break;
                case "--concurrency":
                    opts.Concurrency = ParseInt(key, ReadValue());
                    if (opts.Concurrency < 1)
                        throw new ArgumentException("--concurrency must be >= 1");
                    break;
                case "--max-consecutive-403":
                    opts.MaxConsecutive403 = ParseInt(key, ReadValue());
                    if (opts.MaxConsecutive403 < 0)
                        throw new ArgumentException("--max-consecutive-403 must be >= 0");
                    break;
                case "--max-consecutive-errors":
                    opts.MaxConsecutiveErrors = ParseInt(key, ReadValue());
                    if (opts.MaxConsecutiveErrors < 0)
                        throw new ArgumentException("--max-consecutive-errors must be >= 0");
                    break;
                case "--test-link":
                    opts.TestLink = inlineValue == null || bool.Parse(inlineValue);
                    break;
                case "--output":
                    opts.OutputPath = ReadValue();
                    if (string.IsNullOrWhiteSpace(opts.OutputPath))
                        throw new ArgumentException("--output cannot be empty");
                    break;
                default:
                    throw new ArgumentException($"Unknown --reroll option: {arg}");
            }
        }

        return opts;
    }

    public static string GetUsageText() =>
        """
        Usage: MementoMori.Api --reroll [options]

        Options:
          --world <long>                 Target world ID (default: 5012)
          --delay-ms <int>               Min delay in ms between game-API HTTP requests globally across workers (default: 250; AUTH_BASE is globally capped at >=2500ms)
          --jitter-ms <int>              Optional random jitter ms added on top of request delays (default: 50)
          --target <spec>                Target rule, e.g. "Florence:3,Merlyn:1" (supports '|' OR clauses)
          --near-miss <spec>             Optional near-miss rule to also link & save, e.g. "Florence:1,Merlyn:1|Florence:2"
          --max-attempts <int>           Max guest attempts across all workers (0 = unlimited until target hit, default: 0)
          --concurrency <int>            Parallel independent guest sessions (default: 1)
          --max-consecutive-403 <int>    Consecutive 403/429 backoff waves before aborting (0 = disable abort, default: 5)
          --max-consecutive-errors <int> Consecutive failed attempts before aborting (0 = disable abort, default: 10)
          --test-link                    Also link via auth/addSnsAccount on attempt even if target was not hit
          --output <path>                Append matched/linked accounts to JSONL file
          --help, -h                     Show this help and exit
        """;

    public static TargetRule ParseTargetRule(string spec, IReadOnlyDictionary<string, string>? enTexts = null)
    {
        if (string.IsNullOrWhiteSpace(spec))
            throw new ArgumentException("Target specification cannot be empty.");

        enTexts ??= LoadEnglishTextMap();
        var characters = CharacterTable.GetArray() ?? Array.Empty<CharacterMB>();
        if (characters.Length == 0)
            throw new InvalidOperationException("CharacterTable is empty; Master data not loaded.");

        var clauses = new List<IReadOnlyList<TargetRequirement>>();
        foreach (var rawOr in spec.Split(new[] { '|', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var reqs = new List<TargetRequirement>();
            foreach (var rawPart in rawOr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colonIdx = rawPart.LastIndexOf(':');
                string namePart;
                int count = 1;
                if (colonIdx > 0)
                {
                    namePart = rawPart[..colonIdx].Trim();
                    var countStr = rawPart[(colonIdx + 1)..].Trim();
                    if (!int.TryParse(countStr, out count) || count < 1)
                        throw new ArgumentException($"Invalid target count in '{rawPart}'. Expected Name:Count with Count >= 1.");
                }
                else
                {
                    namePart = rawPart.Trim();
                }

                var resolved = ResolveCharacter(namePart, characters, enTexts);
                var display = GetEnglishName(resolved, enTexts);
                reqs.Add(new TargetRequirement(resolved.Id, display, count));
            }

            if (reqs.Count > 0)
                clauses.Add(reqs);
        }

        if (clauses.Count == 0)
            throw new ArgumentException($"No valid target clauses parsed from '{spec}'.");

        return new TargetRule(clauses);
    }

    public static CharacterMB ResolveCharacter(
        string nameOrId,
        IReadOnlyList<CharacterMB> characters,
        IReadOnlyDictionary<string, string> enTexts)
    {
        if (long.TryParse(nameOrId, out var numericId))
        {
            var byId = characters.FirstOrDefault(c => c.Id == numericId);
            if (byId != null) return byId;
            throw new ArgumentException($"CharacterId {numericId} not found in CharacterTable.");
        }

        var needle = Normalize(nameOrId);
        if (string.IsNullOrEmpty(needle))
            throw new ArgumentException($"Invalid character name '{nameOrId}'.");

        var scored = new List<(CharacterMB Mb, int Rank, string Name1, string Name2)>();
        foreach (var mb in characters)
        {
            if (mb.IsIgnore == true) continue;
            var n1 = GetText(enTexts, mb.NameKey);
            var n2 = GetText(enTexts, mb.Name2Key);
            var norm1 = Normalize(n1);
            var norm21 = Normalize($"{n2}{n1}");
            var norm12 = Normalize($"{n1}{n2}");

            int matchRank;
            if (norm21 == needle || norm12 == needle)
            {
                // Exact full name match (including epithet/prefix such as "Witch Illya")
                matchRank = string.IsNullOrWhiteSpace(n2) ? 0 : 1;
            }
            else if (norm1 == needle)
            {
                // Short name match (e.g. "Florence", "Merlyn"); prefer base non-variant characters
                matchRank = mb.CharacterType == CharacterType.Normal
                    ? (string.IsNullOrWhiteSpace(n2) ? 2 : 3)
                    : 5;
            }
            else
            {
                continue;
            }

            scored.Add((mb, matchRank, n1, n2));
        }

        if (scored.Count == 0)
        {
            var suggestions = characters
                .Where(c => c.IsIgnore != true)
                .Select(c => GetEnglishName(c, enTexts))
                .Where(n => !string.IsNullOrWhiteSpace(n) && Normalize(n).Contains(needle, StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .Take(5)
                .ToList();
            var hint = suggestions.Count > 0 ? $" Did you mean: {string.Join(", ", suggestions)}?" : string.Empty;
            throw new ArgumentException($"Could not resolve character '{nameOrId}' against CharacterTable + English TextResourceTable.{hint}");
        }

        return scored
            .OrderBy(x => x.Rank)
            .ThenByDescending(x => x.Mb.CharacterType == CharacterType.Normal)
            .ThenByDescending(x => x.Mb.RarityFlags == CharacterRarityFlags.SR)
            .ThenBy(x => x.Mb.Id)
            .First()
            .Mb;
    }

    public static IReadOnlyDictionary<string, string> LoadEnglishTextMap()
    {
        try
        {
            return TextResourceTable.ReadAll(LanguageType.enUS);
        }
        catch
        {
            return TextResourceTable.AllResources;
        }
    }

    public static string GetEnglishName(CharacterMB mb, IReadOnlyDictionary<string, string> enTexts)
    {
        var n1 = GetText(enTexts, mb.NameKey);
        var n2 = GetText(enTexts, mb.Name2Key);
        if (string.IsNullOrWhiteSpace(n2)) return n1;
        return $"{n1} ({n2})";
    }

    public static string GetEnglishShortName(CharacterMB mb, IReadOnlyDictionary<string, string> enTexts)
    {
        return GetText(enTexts, mb.NameKey);
    }

    public static string GetText(IReadOnlyDictionary<string, string> enTexts, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        if (enTexts.TryGetValue(key, out var val)) return val;
        var fallback = TextResourceTable.Get(key);
        return fallback == key ? string.Empty : fallback;
    }

    public static string Normalize(string? value) =>
        new((value ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static int ParseInt(string key, string value)
    {
        if (!int.TryParse(value, out var parsed))
            throw new ArgumentException($"Invalid integer for {key}: '{value}'");
        return parsed;
    }

    private static long ParseLong(string key, string value)
    {
        if (!long.TryParse(value, out var parsed))
            throw new ArgumentException($"Invalid integer for {key}: '{value}'");
        return parsed;
    }
}
