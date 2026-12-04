using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace NfsePainel;

public sealed record AdnDocument(long Nsu, string Type, string? AccessKey, byte[] Xml);
public sealed record AdnPage(string Status, string? QueryType, long LastNsu, long MaxNsu, IReadOnlyList<AdnDocument> Documents);

/// <summary>Interprets the contributor API response. Swagger must be consulted before updating field aliases.</summary>
public static class AdnResponseParser
{
    private static readonly string[] BatchNames = ["LoteDFe", "LoteDfe", "Documentos", "DFe"];
    private static readonly string[] PayloadNames = ["ArquivoXml", "DocZip", "Documento", "XmlGZipBase64", "Xml"];

    public static AdnPage Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Resposta da API ADN fora do formato JSON esperado.");

        var status = ReadString(root, "StatusProcessamento", "statusProcessamento", "status") ?? "";
        var queryType = ReadString(root, "TipoConsulta", "tipoConsulta");
        var lastNsu = ReadLong(root, "UltNSU", "UltNsu", "ultNSU", "ultimoNSU") ?? 0;
        var maxNsu = ReadLong(root, "MaxNSU", "MaxNsu", "maxNSU") ?? long.MaxValue;
        var batch = ReadProperty(root, BatchNames);
        if (batch is { ValueKind: JsonValueKind.Object }) batch = ReadProperty(batch.Value, "DFe", "dfe", "Documentos");

        var documents = new List<AdnDocument>();
        if (batch is { ValueKind: JsonValueKind.Array })
        {
            foreach (var item in batch.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Documento recebido em formato incompatível.");
                var nsu = ReadLong(item, "NSU", "Nsu", "nsu") ?? throw new InvalidDataException("Documento sem NSU na resposta da API ADN.");
                var type = ReadString(item, "TipoDocumento", "tipoDocumento", "Schema", "schema") ?? "";
                var key = ReadString(item, "ChaveAcesso", "chaveAcesso", "chave");
                var payload = ReadString(item, PayloadNames) ?? throw new InvalidDataException("Documento sem conteúdo XML na resposta da API ADN.");
                documents.Add(new AdnDocument(nsu, type, key, DecodeXml(payload)));
            }
        }
        else if (status.Contains("NENHUM_DOCUMENTO_LOCALIZADO", StringComparison.OrdinalIgnoreCase) ||
                 status.Contains("SEM_DOCUMENTO_LOCALIZADO", StringComparison.OrdinalIgnoreCase))
        {
            // A documented end-of-queue response contains no batch.
        }
        else if (status.Contains("DOCUMENTO", StringComparison.OrdinalIgnoreCase) || status.Contains("LOCALIZADO", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("A API informou documentos, mas o campo do lote não foi reconhecido. Confirme a Swagger oficial.");
        }
        else if (!string.IsNullOrWhiteSpace(status))
        {
            throw new InvalidDataException("A API retornou um estado de processamento não reconhecido. O cursor foi preservado.");
        }
        else
        {
            throw new InvalidDataException("Resposta da API ADN sem estado ou lote reconhecido. O cursor foi preservado.");
        }

        if (lastNsu < 0 || maxNsu < 0 || documents.Any(item => item.Nsu < 0))
            throw new InvalidDataException("NSU negativo recebido da API ADN.");

        return new AdnPage(status, queryType, lastNsu, maxNsu, documents);
    }

    private static byte[] DecodeXml(string value)
    {
        if (value.TrimStart().StartsWith('<')) return Encoding.UTF8.GetBytes(value);

        byte[] compressed;
        try { compressed = Convert.FromBase64String(value); }
        catch (FormatException exception) { throw new InvalidDataException("Conteúdo XML não está em Base64 válido.", exception); }

        if (compressed.Length >= 2 && compressed[0] == 0x1f && compressed[1] == 0x8b)
        {
            try
            {
                using var source = new MemoryStream(compressed, writable: false);
                using var gzip = new GZipStream(source, CompressionMode.Decompress);
                using var output = new MemoryStream();
                gzip.CopyTo(output);
                return output.ToArray();
            }
            catch (InvalidDataException) { throw; }
            catch (IOException exception) { throw new InvalidDataException("Conteúdo XML compactado inválido.", exception); }
        }

        var decoded = Encoding.UTF8.GetString(compressed);
        if (!decoded.TrimStart().StartsWith('<')) throw new InvalidDataException("Conteúdo recebido não é XML nem GZip/Base64 de XML.");
        return compressed;
    }

    private static JsonElement? ReadProperty(JsonElement element, params string[] names)
    {
        foreach (var property in element.EnumerateObject())
            if (names.Any(name => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return property.Value;
        return null;
    }

    private static string? ReadString(JsonElement element, params string[] names)
    {
        var property = ReadProperty(element, names);
        if (property is null) return null;
        return property.Value.ValueKind switch
        {
            JsonValueKind.String => property.Value.GetString(),
            JsonValueKind.Number => property.Value.GetRawText(),
            _ => null,
        };
    }

    private static long? ReadLong(JsonElement element, params string[] names)
    {
        var text = ReadString(element, names);
        return long.TryParse(text, out var value) ? value : null;
    }
}
