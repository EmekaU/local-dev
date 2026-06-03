using Localdev;
using Localdev.Config;
using Localdev.Docker;
using Localdev.Observe;
using Spectre.Console;

if (args.Length == 0)
{
    AnsiConsole.MarkupLine("[yellow]Usage: localdev <command>[/]");
    AnsiConsole.MarkupLine("  [bold]up[/]     Bring the project up");
    AnsiConsole.MarkupLine("  [bold]down[/]   Tear the project down");
    AnsiConsole.MarkupLine("  [bold]ps[/]     Show component status");
    AnsiConsole.MarkupLine("  [bold]doctor[/] Check environment");
    return;
}

var command = args[0].ToLowerInvariant();

try
{
    switch (command)
    {
        case "up":
            await UpAsync();
            break;
        case "down":
            await DownAsync();
            break;
        case "ps":
            await PsAsync();
            break;
        case "doctor":
            await DoctorAsync();
            break;
        default:
            AnsiConsole.MarkupLine($"[red]Unknown command: {command}[/]");
            break;
    }
}
catch (ConfigNotFoundException)
{
    AnsiConsole.MarkupLine(
        "[red]No .localdev/config.yaml found.[/] Run [bold]localdev init[/] to scaffold one.");
}
catch (ConfigException ex)
{
    AnsiConsole.MarkupLine($"[red]Config error: {ex.Message}[/]");
}
catch (DockerConnectionException ex)
{
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
}
catch (Exception ex)
{
    AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
}

// ── commands ──────────────────────────────────────────────────

async Task UpAsync()
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    var orchestrator = new Orchestrator(docker);

    await AnsiConsole.Status()
        .StartAsync("Starting...", async _ =>
        {
            await orchestrator.UpAsync();
        });

    var observer = new Observer(docker);
    var configPath = ConfigDiscover.Discover(".");
    var config = ConfigParser.Load(configPath);
    var state = await observer.ObserveAsync(config.Project);

    PrintStatus(state);
}

async Task DownAsync()
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    var orchestrator = new Orchestrator(docker);

    await AnsiConsole.Status()
        .StartAsync("Tearing down...", async _ =>
        {
            await orchestrator.DownAsync();
        });

    AnsiConsole.MarkupLine("[green]Project torn down.[/]");
}

async Task PsAsync()
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    try
    {
        var configPath = ConfigDiscover.Discover(".");
        var config = ConfigParser.Load(configPath);
        var observer = new Observer(docker);
        var state = await observer.ObserveAsync(config.Project);
        PrintStatus(state);
    }
    catch (ConfigNotFoundException)
    {
        AnsiConsole.MarkupLine("[grey]No config found — nothing is running.[/]");
    }
}

async Task DoctorAsync()
{
    var table = new Table()
        .AddColumn("Check")
        .AddColumn("Status");

    // Docker reachable
    try
    {
        var docker = DockerClient.FromEnvironment();
        await docker.PingAsync();
        table.AddRow("Docker daemon", "[green]PASS[/]");
    }
    catch (Exception ex)
    {
        table.AddRow("Docker daemon", $"[red]FAIL[/] — {Markup.Escape(ex.Message)}");
    }

    // Config present
    try
    {
        var configPath = ConfigDiscover.Discover(".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count == 0)
            table.AddRow(".localdev/config.yaml", "[green]PASS[/]");
        else
            table.AddRow(".localdev/config.yaml",
                $"[yellow]WARN[/] — {errors.Count} validation issue(s)");
        table.AddRow("  Project", config.Project);
    }
    catch (ConfigNotFoundException)
    {
        table.AddRow(".localdev/config.yaml",
            "[red]FAIL[/] — not found. Run [bold]localdev init[/]");
    }
    catch (ConfigException ex)
    {
        table.AddRow(".localdev/config.yaml",
            $"[red]FAIL[/] — {Markup.Escape(ex.Message)}");
    }

    AnsiConsole.Write(table);
}

void PrintStatus(State state)
{
    var table = new Table()
        .AddColumn("Name")
        .AddColumn("Type")
        .AddColumn("Status")
        .AddColumn("Port");

    foreach (var svc in state.Services)
    {
        var status = svc.Running
            ? (svc.Healthy ? "[green]running[/]" : "[yellow]running (unhealthy)[/]")
            : "[grey]stopped[/]";

        var port = svc.HostPort?.ToString() ?? "-";
        table.AddRow(svc.Name, svc.Type, status, port);
    }

    if (state.Services.Count == 0)
        table.AddRow("[grey](nothing running)[/]", "", "", "");

    AnsiConsole.Write(new Rule($"[bold]{state.Project}[/]").LeftJustified());
    AnsiConsole.Write(table);
}
