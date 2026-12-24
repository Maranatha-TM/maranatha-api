using Microsoft.Extensions.Options;

namespace Maranatha.Api.Setup;

public sealed class AdminRequestsOptions
{
    public const string SectionName = "AdminRequests";

    /// <summary>
    /// The folder the running API watches for admin requests. Empty turns it off (the default;
    /// the Plesk launcher sets it to run/admin-requests). Only the server's own user may be
    /// able to write there.
    /// </summary>
    public string Path { get; set; } = "";
}

/// <summary>
/// Runs <see cref="AdminCommand"/> for whoever has access to the server, inside the API that is
/// already running, so an admin added this way can sign in at once.
///
/// Why not just run <c>Maranatha.Api admins …</c> over SSH: the Plesk server's SSH shell is a
/// chroot without /proc, where .NET can't start. So <c>maranatha-admin</c> (deploy/plesk) writes
/// a request file here instead and waits for the answer. A request, <c>&lt;id&gt;.req</c>, is
/// lines: the verb (<c>add</c> or <c>list</c>), then for <c>add</c> the email, the display name
/// (may be empty) and the password. It is deleted as soon as it is read; the answer goes to
/// <c>&lt;id&gt;.out</c>: <c>exit=&lt;code&gt;</c>, then what the command printed.
/// </summary>
public sealed class AdminRequestService(
    IServiceProvider services, IOptions<AdminRequestsOptions> options, ILogger<AdminRequestService> logger)
    : BackgroundService
{
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var dir = options.Value.Path;
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
        }

        Directory.CreateDirectory(dir);
        using var timer = new PeriodicTimer(PollEvery);
        do
        {
            foreach (var request in Directory.EnumerateFiles(dir, "*.req").Order().ToList())
            {
                await HandleAsync(request);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task HandleAsync(string request)
    {
        var id = System.IO.Path.GetFileNameWithoutExtension(request);
        var answer = System.IO.Path.ChangeExtension(request, ".out");
        int code;
        var output = new StringWriter();

        try
        {
            var lines = await File.ReadAllLinesAsync(request);
            File.Delete(request); // it may hold a password: off the disk before anything else

            var verb = lines.ElementAtOrDefault(0)?.Trim() ?? "";
            string[] args = verb == "add"
                ? ["admins", "add", lines.ElementAtOrDefault(1) ?? "", .. NameWords(lines.ElementAtOrDefault(2))]
                : ["admins", verb];
            var stdin = verb == "add" ? lines.ElementAtOrDefault(3) ?? "" : "";

            code = await AdminCommand.RunAsync(services, args, new StringReader(stdin), output);
            logger.LogInformation("Admin request {Id}: {Verb} {Email} -> exit {Code}.",
                id, verb, verb == "add" ? lines.ElementAtOrDefault(1) : null, code);
        }
        catch (Exception ex)
        {
            code = 1;
            await output.WriteLineAsync($"failed: {ex.Message}");
            logger.LogError(ex, "Admin request {Id} failed.", id);
            File.Delete(request);
        }

        var temp = answer + ".tmp";
        await File.WriteAllTextAsync(temp, $"exit={code}\n{output}");
        File.Move(temp, answer, overwrite: true);
    }

    private static string[] NameWords(string? name) =>
        string.IsNullOrWhiteSpace(name) ? [] : [name.Trim()];
}
