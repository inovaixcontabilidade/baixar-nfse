using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PortalNfseLocal;

namespace NfsePainel;

public sealed record SavedNfse(string AccessKey, string EmitterCnpj, DateOnly IssueDate, string Path);
public sealed record SaveOutcome(SavedNfse Document, bool IsNew);

public sealed class DownloadStore
{
    private static readonly XNamespace Ns = "http://www.sped.fazenda.gov.br/nfse";
    private static readonly Regex Digits = new("^[0-9]{50}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly string _root;
    private readonly string _cacheRoot;

    public DownloadStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Informe a pasta de saída.", nameof(root));
        _root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim()));
        _cacheRoot = Path.Combine(_root, ".controle-adn", "cache");
    }

    public string Root => _root;

    public SaveOutcome? CacheIssued(byte[] xml, string requestedCnpj, AdnEnvironment environment)
    {
        if (!NfseRules.TryReadIssuedNfse(xml, out var metadata)) return null;
        var cnpj = NfseRules.NormalizeCnpj(requestedCnpj);
        if (metadata.EmitterCnpj != cnpj) return null;

        var key = ReadAccessKey(xml);
        if (key is null) return null;
        var target = BuildPath(Path.Combine(_cacheRoot, EnvironmentFolder(environment)), cnpj, metadata.IssueDate, key);
        return SaveBytes(target, xml, key, cnpj, metadata.IssueDate);
    }

    public IReadOnlyList<SavedNfse> ExportCached(string cnpj, AdnEnvironment environment, DateRange range)
    {
        var normalized = NfseRules.NormalizeCnpj(cnpj);
        var directory = Path.Combine(_cacheRoot, EnvironmentFolder(environment), normalized);
        if (!Directory.Exists(directory)) return Array.Empty<SavedNfse>();

        var exported = new List<SavedNfse>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.xml", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(path);
            if (!NfseRules.TryReadIssuedNfse(bytes, out var metadata) || metadata.EmitterCnpj != normalized || !range.Contains(metadata.IssueDate)) continue;
            var key = ReadAccessKey(bytes);
            if (key is null) continue;
            var target = BuildPath(Path.Combine(_root, EnvironmentFolder(environment)), normalized, metadata.IssueDate, key);
            var outcome = SaveBytes(target, bytes, key, normalized, metadata.IssueDate);
            if (outcome is not null) exported.Add(outcome.Document);
        }
        return exported;
    }

    private static string BuildPath(string root, string cnpj, DateOnly issueDate, string key) =>
        Path.Combine(root, cnpj, $"{issueDate:yyyy-MM}", $"{key}.xml");

    private static string EnvironmentFolder(AdnEnvironment environment) =>
        environment == AdnEnvironment.Production ? "Produção" : "Produção restrita";

    private static SaveOutcome? SaveBytes(string target, byte[] xml, string key, string cnpj, DateOnly issueDate)
    {
        var folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);

        if (File.Exists(target))
        {
            var current = File.ReadAllBytes(target);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(current), SHA256.HashData(xml)))
                throw new IOException($"Já existe XML diferente para a chave {key}; o arquivo anterior foi preservado.");
            return new SaveOutcome(new SavedNfse(key, cnpj, issueDate, target), false);
        }

        var temporary = Path.Combine(folder, $".{key}.{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            File.WriteAllBytes(temporary, xml);
            try { File.Move(temporary, target, overwrite: false); created = true; }
            catch (IOException) when (File.Exists(target))
            {
                var current = File.ReadAllBytes(target);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(current), SHA256.HashData(xml)))
                    throw new IOException($"Já existe XML diferente para a chave {key}; o arquivo anterior foi preservado.");
            }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }

        return new SaveOutcome(new SavedNfse(key, cnpj, issueDate, target), created);
    }

    public IReadOnlyList<SavedNfse> List(string cnpj, AdnEnvironment environment, DateRange range)
    {
        var normalized = NfseRules.NormalizeCnpj(cnpj);
        var directory = Path.Combine(_root, EnvironmentFolder(environment), normalized);
        if (!Directory.Exists(directory)) return Array.Empty<SavedNfse>();

        var results = new List<SavedNfse>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.xml", SearchOption.AllDirectories))
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                if (!NfseRules.TryReadIssuedNfse(bytes, out var metadata) || metadata.EmitterCnpj != normalized || !range.Contains(metadata.IssueDate)) continue;
                var key = ReadAccessKey(bytes);
                if (key is not null) results.Add(new SavedNfse(key, normalized, metadata.IssueDate, path));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return results.OrderBy(item => item.IssueDate).ThenBy(item => item.AccessKey, StringComparer.Ordinal).ToArray();
    }

    private static string? ReadAccessKey(byte[] xml)
    {
        try
        {
            using var stream = new MemoryStream(xml, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root;
            var id = root?.Element(Ns + "infNFSe")?.Attribute("Id")?.Value;
            if (string.IsNullOrWhiteSpace(id)) return null;
            var key = id.StartsWith("NFS", StringComparison.Ordinal) ? id[3..] : id;
            return Digits.IsMatch(key) ? key : null;
        }
        catch (Exception exception) when (exception is XmlException or IOException) { return null; }
    }
}

public sealed class NsuCursorStore(string outputRoot)
{
    private readonly string _directory = Path.Combine(Path.GetFullPath(outputRoot), ".controle-adn");

    public long Read(string cnpj, AdnEnvironment environment)
    {
        var file = GetPath(cnpj, environment);
        if (!File.Exists(file)) return 0;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.TryGetProperty("lastNsu", out var value) && value.TryGetInt64(out var nsu) && nsu >= 0) return nsu;
        }
        catch (JsonException) { }
        throw new InvalidDataException("O arquivo de controle NSU está inválido. O cursor não foi reiniciado para evitar saltar documentos.");
    }

    public void Write(string cnpj, AdnEnvironment environment, long nsu)
    {
        if (nsu < 0) throw new ArgumentOutOfRangeException(nameof(nsu));
        Directory.CreateDirectory(_directory);
        var path = GetPath(cnpj, environment);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(new { cnpj, environment = environment.ToString(), lastNsu = nsu }));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private string GetPath(string cnpj, AdnEnvironment environment) =>
        Path.Combine(_directory, $"{environment.ToString().ToLowerInvariant()}-{NfseRules.NormalizeCnpj(cnpj)}.json");
}
