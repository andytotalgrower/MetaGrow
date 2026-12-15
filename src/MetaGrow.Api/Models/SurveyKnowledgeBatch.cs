using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MetaGrow.Api.Models;

// The importer and daily builder produce the same stream. Require both families, a matching checksum
// and an explicit completion record so a broken pipe cannot withdraw valid visits.
internal sealed class SurveyKnowledgeBatch
{
    public DataTable Rows { get; } = new();
    public int Bananas { get; private set; }
    public int MultiCrop { get; private set; }
    public int Linked { get; private set; }
    public int Signals { get; private set; }
    public int Statements { get; private set; }
    public int Mentions { get; private set; }

    private SurveyKnowledgeBatch()
    {
        Rows.Columns.Add("CaseKey", typeof(string));
        Rows.Columns.Add("ContentHash", typeof(string));
        Rows.Columns.Add("Payload", typeof(string));
        Rows.PrimaryKey = [Rows.Columns[0]];
    }

    internal static async Task<SurveyKnowledgeBatch> Read(TextReader source, CancellationToken token)
    {
        var batch = new SurveyKnowledgeBatch();
        using var checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (await source.ReadLineAsync(token) is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var row = document.RootElement;
            if (row.TryGetProperty("complete", out var end))
            {
                var bananas = row.GetProperty("linkedB").GetInt32();
                var multi = row.GetProperty("linkedM").GetInt32();
                if (bananas <= 0 || multi <= 0 || batch.Bananas < bananas || batch.MultiCrop < multi ||
                    batch.Bananas != row.GetProperty("B").GetInt32() || batch.MultiCrop != row.GetProperty("M").GetInt32() ||
                    end.GetString() != Convert.ToHexStringLower(checksum.GetHashAndReset()) ||
                    await source.ReadLineAsync(token) is not null)
                    throw new InvalidDataException("Invalid survey graph completion record.");
                batch.Linked = bananas + multi;
                batch.Signals = row.GetProperty("signals").GetInt32();
                batch.Statements = row.GetProperty("statements").GetInt32();
                batch.Mentions = row.GetProperty("mentions").GetInt32();
                if (batch.Signals < batch.Linked || batch.Statements < batch.Linked || batch.Mentions < batch.Linked)
                    throw new InvalidDataException("Incomplete survey graph relationships.");
                return batch;
            }

            var key = row.GetProperty("key").GetString();
            if (key is not { Length: 64 } || !key.All(char.IsAsciiHexDigit) ||
                row.GetProperty("interpretation").GetProperty("key").GetString() != key)
                throw new InvalidDataException("Invalid survey graph key.");
            switch (row.GetProperty("family").GetString())
            {
                case "B": batch.Bananas++; break;
                case "M": batch.MultiCrop++; break;
                default: throw new InvalidDataException("Unknown survey family.");
            }
            var bytes = Encoding.UTF8.GetBytes(line);
            checksum.AppendData(bytes);
            batch.Rows.Rows.Add(key, Convert.ToHexStringLower(SHA256.HashData(bytes)), line);
        }
        throw new InvalidDataException("Incomplete survey graph stream.");
    }
}
