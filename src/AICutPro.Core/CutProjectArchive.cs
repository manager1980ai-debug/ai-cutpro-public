using System.Globalization;
using System.Text;

namespace AICutPro.Core;

public sealed record CutProjectArchiveEntry(string Id, DateTimeOffset SavedAtUtc, string Name, string Material)
{
    public string? OrderNumber { get; init; }
}
public sealed record CutProjectArchiveSearch(IReadOnlyList<CutProjectArchiveEntry> Matches, int Scanned, int Unreadable);
public sealed record CutProjectArchiveRecent(IReadOnlyList<CutProjectArchiveEntry> Entries, int Unreadable)
{
    public IReadOnlyList<CutProjectArchiveEntry> Find(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Entries;
        string[] dateFormats = ["yyyy-MM-dd", "dd.MM.yyyy"];
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(text => (Text: text, Day: DateOnly.TryParseExact(text, dateFormats,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : (DateOnly?)null))
            .ToArray();
        return Entries.Where(entry =>
        {
            var savedDay = DateOnly.FromDateTime(entry.SavedAtUtc.LocalDateTime);
            return terms.All(term => term.Day is { } day ? day == savedDay :
                entry.Name.Contains(term.Text, StringComparison.OrdinalIgnoreCase) ||
                entry.Material.Contains(term.Text, StringComparison.OrdinalIgnoreCase) ||
                entry.OrderNumber?.Contains(term.Text, StringComparison.OrdinalIgnoreCase) == true);
        }).ToArray();
    }
}

/// <summary>Local independent snapshots of verified project data. No machine state.</summary>
public sealed class CutProjectArchive(string directory)
{
    private const string TimestampPattern = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private const int MaxBytes = 20_000_000;
    public const int RecentLimit = 30;
    private readonly string _directory = Path.GetFullPath(directory);
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public CutProjectArchiveEntry Save(CutProject project)
    {
        var json = CutProjectSerializer.Serialize(project);
        if (Utf8.GetByteCount(json) > MaxBytes)
            throw new FormatException("Снимок проекта слишком большой для архива.");
        var now = DateTimeOffset.UtcNow;
        var id = now.ToString(TimestampPattern, CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(_directory);
        CutProjectFile.WriteSnapshot(Path.Combine(_directory, id + ".json"), json, overwrite: false);
        return new(id, now, project.Name, project.Material) { OrderNumber = project.OrderNumber };
    }

    private static bool TryParseId(string id, out DateTimeOffset timestamp)
    {
        timestamp = default;
        var separator = id.LastIndexOf('-');
        return separator > 0 && id.Length - separator == 33 &&
            Guid.TryParseExact(id[(separator + 1)..], "N", out _) &&
            DateTimeOffset.TryParseExact(id[..separator], TimestampPattern, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out timestamp);
    }

    public CutProject Open(string id) => CutProjectSerializer.Deserialize(ReadSnapshot(id));

    /// <summary>Compare two persisted versions; never open either as the working project.</summary>
    public IReadOnlyList<string> Compare(string baselineId, string candidateId)
    {
        if (string.Equals(baselineId, candidateId, StringComparison.Ordinal))
            throw new ArgumentException("Для сравнения выберите два разных снимка.");
        return CutProjectArchiveComparison.Describe(Open(baselineId), Open(candidateId));
    }


    /// <summary>Copy a validated snapshot without reopening it or replacing any file.</summary>
    public string ExportCopy(string id, string destination)
    {
        if (!string.Equals(Path.GetExtension(destination), ".json", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Для копии архива укажите новый файл .json.");
        var json = ReadSnapshot(id);
        var project = CutProjectSerializer.Deserialize(json);
        CutProjectFile.WriteSnapshot(destination, json, overwrite: false);
        return project.Name;
    }

    private string ReadSnapshot(string id)
    {
        if (!TryParseId(id, out _))
            throw new FormatException("Неизвестный идентификатор архивного проекта.");
        var path = Path.Combine(_directory, id + ".json");
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new FormatException("Ссылка не является архивным снимком.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is < 1 or > MaxBytes)
            throw new FormatException("Недопустимый размер архивного проекта.");
        var bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new FormatException("Размер архивного снимка изменился при чтении.");
        return Utf8.GetString(bytes);
    }

    public CutProjectArchiveRecent ListRecent() => CaptureCatalog().ReadPage(0);

    // Freeze identifiers for this dialog, so a save in another window cannot
    // shift earlier results onto a later page. Only the selected page is read.
    public Catalog CaptureCatalog()
    {
        if (!Directory.Exists(_directory))
            return new(this, []);
        var known = Directory.EnumerateFiles(_directory, "*.json")
            .Select(Path.GetFileNameWithoutExtension).Where(id => id is not null)
            .Select(id => (Id: id!, Time: TryParseId(id!, out var time) ? time : (DateTimeOffset?)null))
            .Where(item => item.Time is not null)
            .OrderByDescending(item => item.Time).ThenByDescending(item => item.Id, StringComparer.Ordinal)
            .Select(item => (item.Id, item.Time!.Value)).ToArray();
        return new(this, known);
    }

    public sealed class Catalog
    {
        private readonly CutProjectArchive _archive;
        private readonly (string Id, DateTimeOffset Time)[] _known;

        internal Catalog(CutProjectArchive archive, (string Id, DateTimeOffset Time)[] known)
        {
            _archive = archive;
            _known = known;
        }

        public int PageCount => _known.Length == 0 ? 1 : 1 + (_known.Length - 1) / RecentLimit;

        public CutProjectArchiveSearch Search(string query, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length > 200)
                throw new FormatException("Для поиска по архиву введите от 1 до 200 символов.");
            var matches = new List<CutProjectArchiveEntry>();
            var unreadable = 0;
            for (var index = 0; index < PageCount; index++)
            {
                var page = ReadPage(index, cancellationToken);
                matches.AddRange(page.Find(query));
                unreadable += page.Unreadable;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(matches.AsReadOnly(), _known.Length, unreadable);
        }

        public CutProjectArchiveRecent ReadPage(int pageIndex, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pageIndex < 0 || pageIndex >= PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageIndex));
            var entries = new List<CutProjectArchiveEntry>(RecentLimit);
            int unreadable = 0;
            foreach (var item in _known.Skip(pageIndex * RecentLimit).Take(RecentLimit))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var project = _archive.Open(item.Id);
                    entries.Add(new(item.Id, item.Time, project.Name, project.Material)
                        { OrderNumber = project.OrderNumber });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                {
                    unreadable++;
                }
            }
            return new(entries.AsReadOnly(), unreadable);
        }
    }
}
