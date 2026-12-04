using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using NfsePainel;
using PortalNfseLocal;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
builder.Services.AddSingleton<ScanCoordinator>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    var isLocal = context.Connection.RemoteIpAddress?.Equals(IPAddress.Loopback) == true &&
                  context.Connection.LocalIpAddress?.Equals(IPAddress.Loopback) == true &&
                  context.Request.Host.Host == "127.0.0.1";
    if (!isLocal)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    if (context.Request.Headers.Origin.Count > 0)
    {
        if (!Uri.TryCreate(context.Request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) ||
            origin.Scheme != "http" || origin.Host != "127.0.0.1" || origin.Port != context.Request.Host.Port)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/defaults", () =>
{
    var period = NfseRules.PreviousCompleteMonth(DateOnly.FromDateTime(DateTime.Today));
    var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    return Results.Ok(new
    {
        startDate = period.Start.ToString("yyyy-MM-dd"),
        endDate = period.End.ToString("yyyy-MM-dd"),
        outputDirectory = Path.Combine(documents, "NFS-e"),
        productionUrl = "https://adn.nfse.gov.br/contribuintes",
        restrictedUrl = "https://adn.producaorestrita.nfse.gov.br/contribuintes",
    });
});

app.MapPost("/api/scans", (ScanRequest request, ScanCoordinator scans) =>
{
    try
    {
        var snapshot = scans.Start(request);
        return Results.Accepted($"/api/scans/{snapshot.Id}", snapshot);
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
    catch (FormatException) { return Results.BadRequest(new { message = "O arquivo A1 não está codificado corretamente. Selecione novamente." }); }
    catch (InvalidOperationException exception) { return Results.Conflict(new { message = exception.Message }); }
});

app.MapGet("/api/scans/{id:guid}", (Guid id, ScanCoordinator scans) =>
    scans.Get(id) is { } snapshot ? Results.Ok(snapshot) : Results.NotFound(new { message = "Consulta não encontrada." }));

app.MapDelete("/api/scans/{id:guid}", (Guid id, ScanCoordinator scans) =>
    scans.Cancel(id) ? Results.Accepted() : Results.BadRequest(new { message = "Não há consulta ativa para cancelar." }));

app.MapGet("/api/documents", (string cnpj, string startDate, string endDate, string outputDirectory, string environment, ScanCoordinator scans) =>
{
    try { return Results.Ok(scans.List(cnpj, startDate, endDate, outputDirectory, environment)); }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
    catch (IOException exception) { return Results.Conflict(new { message = exception.Message }); }
    catch (UnauthorizedAccessException) { return Results.BadRequest(new { message = "O painel não tem permissão para ler a pasta selecionada." }); }
});

app.MapGet("/api/xml", (string cnpj, string date, string key, string outputDirectory, string environment) =>
{
    try
    {
        var normalized = NfseRules.NormalizeCnpj(cnpj);
        var environmentFolder = environment.Equals("restricted", StringComparison.OrdinalIgnoreCase) ? "Produção restrita" :
            environment.Equals("production", StringComparison.OrdinalIgnoreCase) ? "Produção" : null;
        if (environmentFolder is null) return Results.BadRequest(new { message = "Ambiente local inválido." });
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", out var issueDate) || key.Length != 50 || !key.All(char.IsAsciiDigit))
            return Results.BadRequest(new { message = "Identificação local do XML inválida." });
        var path = Path.GetFullPath(Path.Combine(outputDirectory, environmentFolder, normalized, $"{issueDate:yyyy-MM}", $"{key}.xml"));
        var expectedRoot = Path.GetFullPath(outputDirectory + Path.DirectorySeparatorChar);
        if (!path.StartsWith(expectedRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return Results.NotFound();
        return Results.File(path, "application/xml; charset=utf-8");
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
});

app.MapPost("/api/open-folder", (FolderRequest request) =>
{
    try
    {
        var path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(request.Path));
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        return Results.Ok();
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
    {
        return Results.BadRequest(new { message = "Não foi possível abrir a pasta escolhida." });
    }
});

app.MapPost("/api/open-logs", (FolderRequest request) =>
{
    try
    {
        var path = LocalDiagnosticLog.GetLogDirectory(request.Path);
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
        return Results.Ok();
    }
    catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
    {
        return Results.BadRequest(new { message = "Não foi possível abrir a pasta dos logs locais." });
    }
});

await app.StartAsync();
var server = app.Services.GetRequiredService<IServer>();
var address = server.Features.Get<IServerAddressesFeature>()?.Addresses.SingleOrDefault();
if (address is not null)
{
    var url = address.TrimEnd('/') + "/";
    Console.WriteLine("Painel NFS-e local iniciado. Feche esta janela para encerrar.");
    Console.WriteLine($"Endereço: {url}");
    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
    catch { Console.WriteLine("Abra o endereço acima no navegador."); }
}
await app.WaitForShutdownAsync();

public sealed record FolderRequest(string Path);
