using Localdev;
using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Localdev.Observe;
using Localdev.Services;
using Spectre.Console;

// ── Help / no args ─────────────────────────────────────────────

if (args.Length == 0)
{
    PrintUsage();
    return;
}

var command = args[0].ToLowerInvariant();

// ── Ctrl+C handler ──────────────────────────────────────────────

var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // don't terminate immediately
    AnsiConsole.MarkupLine("\n[yellow]Interrupted. Cleaning up...[/]");
    cts.Cancel();
};

// ── Route ──────────────────────────────────────────────────────

try
{
    switch (command)
    {
        case "up":          await UpAsync(args, cts.Token); break;
        case "down":        await DownAsync(args, cts.Token); break;
        case "ps":          await PsAsync(args, cts.Token); break;
        case "logs":        await LogsAsync(args, cts.Token); break;
        case "exec":        await ExecAsync(args, cts.Token); break;
        case "rebuild":     await RebuildAsync(args, cts.Token); break;
        case "recreate":    await RecreateAsync(args, cts.Token); break;
        case "doctor":      await DoctorAsync(args, cts.Token); break;
        case "clean":       await CleanAsync(args, cts.Token); break;
        case "init":        await InitAsync(args, cts.Token); break;
        case "help":
        case "--help":
        case "-h":          PrintHelp(args.Length > 1 ? args[1] : null); break;
        default:
            AnsiConsole.MarkupLine($"[red]Unknown command: {command}[/]");
            PrintUsage();
            break;
    }
}
catch (OperationCanceledException)
{
    AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
}
catch (ConfigNotFoundException)
{
    AnsiConsole.MarkupLine(
        "[red]No .localdev/config.yaml found.[/] Run [bold]localdev init[/] to scaffold one.");
}
catch (ConfigException ex)
{
    AnsiConsole.MarkupLine($"[red]Config error: {Markup.Escape(ex.Message)}[/]");
}
catch (DockerConnectionException ex)
{
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
}
catch (LocaldevException ex)
{
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
}
catch (Exception ex)
{
    AnsiConsole.MarkupLine("[red]This is a bug. Please report it with the stack trace below.[/]");
    AnsiConsole.WriteException(ex, ExceptionFormats.ShortenEverything);
}

// ── Commands ───────────────────────────────────────────────────

async Task UpAsync(string[] args, CancellationToken ct)
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync(ct);

    var orchestrator = new Orchestrator(docker);
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    var steps = new List<OrchestratorStep>();
    var progress = new Progress<OrchestratorStep>(step =>
    {
        lock (steps) { steps.Add(step); }
    });

    await AnsiConsole.Live(new Panel(""))
        .StartAsync(async ctx =>
        {
            progress.ProgressChanged += (_, step) =>
            {
                ctx.UpdateTarget(RenderProgressPanel(steps, stopwatch.Elapsed));
            };

            await orchestrator.UpAsync(progress: progress, ct: ct);
        });

    stopwatch.Stop();

    var state = await orchestrator.StatusAsync(ct: ct);
    PrintStatus(state);
}

async Task DownAsync(string[] args, CancellationToken ct)
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync(ct);

    var orchestrator = new Orchestrator(docker);

    await AnsiConsole.Status()
        .StartAsync("Tearing down...", async _ =>
        {
            await orchestrator.DownAsync(ct: ct);
        });

    AnsiConsole.MarkupLine("[green]Project torn down.[/]");
}

async Task PsAsync(string[] args, CancellationToken ct)
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    var showAll = args.Contains("--all");
    var jsonOutput = args.Contains("-o") && args.SkipWhile(a => a != "-o").Skip(1).FirstOrDefault() == "json";

    if (showAll)
    {
        // Show all projects on this machine
        var observer = new Observer(docker, new LocalStackClient());
        var allContainers = await docker.ListContainersAsync(
            new Dictionary<string, string> { [Labels.ManagedBy] = Labels.ManagedByValue });

        var projects = allContainers
            .Select(c => c.Labels?.GetValueOrDefault(Labels.Project))
            .Where(p => p is not null)
            .Distinct()
            .Cast<string>();

        foreach (var project in projects)
        {
            var state = await observer.ObserveAsync(project);
            PrintStatus(state);
            AnsiConsole.WriteLine();
        }
    }
    else
    {
        try
        {
            var configPath = ConfigDiscover.Discover(".");
            var config = ConfigParser.Load(configPath);
            var observer = new Observer(docker, new LocalStackClient());
            var state = await observer.ObserveAsync(config.Project);

            if (jsonOutput)
            {
                var json = System.Text.Json.JsonSerializer.Serialize(state,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                Console.WriteLine(json);
            }
            else
            {
                PrintStatus(state);
            }
        }
        catch (ConfigNotFoundException)
        {
            AnsiConsole.MarkupLine("[grey]No config found — nothing is running.[/]");
        }
    }
}

async Task LogsAsync(string[] args, CancellationToken ct)
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    var configPath = ConfigDiscover.Discover(".");
    var config = ConfigParser.Load(configPath);
    var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(configPath))!;

    var orchestrator = new Orchestrator(docker);
    var services = Translator.Services(config, projectRoot, docker, new LocalStackClient());

    var component = args.Length > 1 && !args[1].StartsWith('-') ? args[1] : null;
    var follow = args.Contains("-f") || args.Contains("--follow");
    var tail = args.Contains("--tail") && int.TryParse(
        args.SkipWhile(a => a != "--tail").Skip(1).FirstOrDefault(), out var n) ? n : (int?)null;
    var since = args.Contains("--since")
        ? args.SkipWhile(a => a != "--since").Skip(1).FirstOrDefault()
        : null;

    if (component is not null)
    {
        var svc = services.FirstOrDefault(s => s.Name == component);
        if (svc is null)
        {
            AnsiConsole.MarkupLine($"[red]Unknown component: {component}[/]");
            return;
        }

        if (svc is ILogProvider logProvider)
        {
            await foreach (var line in logProvider.StreamLogsAsync(follow))
            {
                AnsiConsole.MarkupLine($"[dim]{component}[/] {Markup.Escape(line)}");
            }
        }
        else
        {
            AnsiConsole.MarkupLine($"[yellow]{component} does not provide logs.[/]");
        }
    }
    else
    {
        // Stream all logs multiplexed
        var logProviders = services.OfType<ILogProvider>().ToList();
        if (logProviders.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No log-producing services.[/]");
            return;
        }

        var logCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var tasks = logProviders.Select(async lp =>
        {
            var name = (lp as IService)?.Name ?? "unknown";
            await foreach (var line in lp.StreamLogsAsync(follow, logCts.Token))
            {
                AnsiConsole.MarkupLine($"[bold]{name}[/] {Markup.Escape(line)}");
            }
        });

        await Task.WhenAll(tasks);
    }
}

async Task ExecAsync(string[] args, CancellationToken ct)
{
    if (args.Length < 3)
    {
        AnsiConsole.MarkupLine("[red]Usage: localdev exec <component> <command>[/]");
        return;
    }

    var component = args[1];
    var cmdParts = args.Skip(2).ToArray();

    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    // Look up the project to construct the full container name
    var configPath = ConfigDiscover.Discover(".");
    var config = ConfigParser.Load(configPath);
    var containerName = Naming.Container(config.Project, component);

    var containers = await docker.ListContainersAsync(ct: ct);
    var running = containers.FirstOrDefault(c => c.Name == containerName && c.State == "running");
    if (running is null)
    {
        AnsiConsole.MarkupLine(
            $"[yellow]Container '{containerName}' is not running.[/] " +
            $"Run [bold]localdev up[/] first.");
        return;
    }

    var exitCode = await docker.ExecInteractiveAsync(containerName, cmdParts);

    if (exitCode != 0)
        Environment.ExitCode = (int)exitCode;
}

async Task RebuildAsync(string[] args, CancellationToken ct)
{
    if (args.Length < 2)
    {
        AnsiConsole.MarkupLine("[red]Usage: localdev rebuild <component>[/]");
        return;
    }

    var component = args[1];

    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync();

    var configPath = ConfigDiscover.Discover(".");
    var config = ConfigParser.Load(configPath);
    var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(configPath))!;

    var services = Translator.Services(config, projectRoot, docker, new LocalStackClient());
    var svc = services.FirstOrDefault(s => s.Name == component);

    if (svc is null)
    {
        AnsiConsole.MarkupLine($"[red]Unknown component: {component}[/]");
        return;
    }

    await AnsiConsole.Status()
        .StartAsync($"Rebuilding {component}...", async ctx =>
        {
            ctx.Status = $"Stopping {component}...";
            await svc.StopAsync();

            ctx.Status = $"Rebuilding image for {component}...";
            if (svc is EcsService ecs)
            {
                await ecs.StartAsync(forceRebuild: true, ct);
            }
            else
            {
                await svc.StartAsync();
            }

            ctx.Status = $"Waiting for {component} to be healthy...";
            for (var i = 0; i < 60; i++)
            {
                var err = await svc.HealthcheckAsync();
                if (err is null) break;
                await Task.Delay(1000);
            }
        });

    AnsiConsole.MarkupLine($"[green]{component} rebuilt.[/]");
}

async Task RecreateAsync(string[] args, CancellationToken ct)
{
    AnsiConsole.MarkupLine("[yellow]Tearing down and recreating...[/]");
    await DownAsync(args, ct);
    AnsiConsole.WriteLine();
    await UpAsync(args, ct);
}

async Task DoctorAsync(string[] args, CancellationToken ct)
{
    var table = new Table()
        .AddColumn("Check")
        .AddColumn("Status");

    // Docker reachable
    try
    {
        var docker = DockerClient.FromEnvironment();
        await docker.PingAsync(ct);
        table.AddRow("Docker daemon", "[green]PASS[/]");

        try
        {
            var version = await docker.GetVersionAsync(ct);
            table.AddRow("Docker version", $"[grey]{Markup.Escape(version)}[/]");
        }
        catch { table.AddRow("Docker version", "[grey]unknown[/]"); }
    }
    catch (Exception ex)
    {
        table.AddRow("Docker daemon", $"[red]FAIL[/] — {Markup.Escape(ex.Message)}");
    }

    // Config present and valid
    try
    {
        var configPath = ConfigDiscover.Discover(".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count == 0)
        {
            table.AddRow(".localdev/config.yaml", "[green]PASS[/]");
            table.AddRow("  Project", config.Project);

            // List components for visibility
            if (config.Ecs.Count > 0)
                table.AddRow("  ECS components", string.Join(", ", config.Ecs.Select(e => e.Name)));
            if (config.Lambdas.Count > 0)
                table.AddRow("  Lambdas", string.Join(", ", config.Lambdas.Select(l => l.Name)));
            if (config.Datastores.Count > 0)
                table.AddRow("  Datastores", string.Join(", ", config.Datastores.Select(d => d.Name)));
            if (config.Resources.S3.Count > 0)
                table.AddRow("  S3 buckets", string.Join(", ", config.Resources.S3.Select(b => b.Name)));
            if (config.Resources.SQS.Count > 0)
                table.AddRow("  SQS queues", string.Join(", ", config.Resources.SQS.Select(q => q.Name)));
            if (config.Resources.SNS.Count > 0)
                table.AddRow("  SNS topics", string.Join(", ", config.Resources.SNS.Select(t => t.Name)));
        }
        else
        {
            table.AddRow(".localdev/config.yaml",
                $"[red]FAIL[/] — {errors.Count} validation issue(s)");
            foreach (var err in errors)
                table.AddRow("", $"[red]{Markup.Escape(err)}[/]");
        }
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

    // Check .dockerignore
    try
    {
        var configPath = ConfigDiscover.Discover(".");
        var projectDir = Path.GetDirectoryName(Path.GetDirectoryName(configPath)) ?? ".";
        var dockerignorePath = Path.Combine(projectDir, ".dockerignore");
        if (File.Exists(dockerignorePath))
            table.AddRow(".dockerignore", "[green]PASS[/]");
        else
            table.AddRow(".dockerignore", "[yellow]WARN[/] — missing. Run [bold]localdev init[/] to generate one.");
    }
    catch (ConfigNotFoundException)
    {
        // already handled
    }

    // Platform detection (informational)
    if (OperatingSystem.IsLinux() && File.Exists("/proc/version"))
    {
        var version = File.ReadAllText("/proc/version");
        if (version.Contains("Microsoft") || version.Contains("WSL"))
            table.AddRow("Platform", "[grey]INFO[/] — running in WSL2");
    }

    // LocalStack version
    table.AddRow("LocalStack image", $"[grey]INFO[/] — {LocalStackManager.DefaultImage}");

    AnsiConsole.Write(table);
}

async Task CleanAsync(string[] args, CancellationToken ct)
{
    var docker = DockerClient.FromEnvironment();
    await docker.PingAsync(ct);

    AnsiConsole.MarkupLine("[yellow]Removing all localdev-managed Docker artifacts...[/]");

    // 1. Stop and remove all containers
    var containers = await docker.ListContainersAsync(
        new Dictionary<string, string> { [Labels.ManagedBy] = Labels.ManagedByValue },
        ct: ct);

    foreach (var c in containers)
    {
        AnsiConsole.MarkupLine($"  [dim]Stopping[/] [bold]{c.Name}[/]...");
        try { await docker.StopContainerAsync(c.Name, ct); } catch { }
        try { await docker.RemoveContainerAsync(c.Name, ct); } catch { }
    }

    // 2. Remove all localdev networks.
    // Query Docker for every network and remove any named "localdev-*".
    try
    {
        var raw = new Docker.DotNet.DockerClientConfiguration(
            new Uri(DockerClient.ResolveDockerHost())).CreateClient();

        var networks = await raw.Networks.ListNetworksAsync(new Docker.DotNet.Models.NetworksListParameters(), ct);
        foreach (var net in networks)
        {
            if (net.Name?.StartsWith("localdev-") == true)
            {
                AnsiConsole.MarkupLine($"  [dim]Removing network[/] [bold]{net.Name}[/]...");
                try { await raw.Networks.DeleteNetworkAsync(net.ID, ct); } catch { }
            }
        }
        raw.Dispose();
    }
    catch { }

    // 3. Remove all localdev volumes.
    try
    {
        var raw = new Docker.DotNet.DockerClientConfiguration(
            new Uri(DockerClient.ResolveDockerHost())).CreateClient();

        var volumes = await raw.Volumes.ListAsync(ct);
        foreach (var vol in volumes.Volumes)
        {
            if (vol.Name?.StartsWith("localdev-") == true)
            {
                AnsiConsole.MarkupLine($"  [dim]Removing volume[/] [bold]{vol.Name}[/]...");
                try { await raw.Volumes.RemoveAsync(vol.Name, true, ct); } catch { }
            }
        }
        raw.Dispose();
    }
    catch { }

    AnsiConsole.MarkupLine("[green]Clean complete. " +
        "Run [bold]docker system prune[/] to remove unused images.[/]");
}

async Task InitAsync(string[] args, CancellationToken ct)
{
    var currentDir = Directory.GetCurrentDirectory();
    var localdevDir = Path.Combine(currentDir, ".localdev");

    if (Directory.Exists(localdevDir) && File.Exists(Path.Combine(localdevDir, "config.yaml")))
    {
        AnsiConsole.MarkupLine("[yellow].localdev/config.yaml already exists.[/]");
        return;
    }

    var projectName = AnsiConsole.Ask<string>(
        "[bold]Project name[/] (lowercase, alphanumeric, hyphens):", "my-project");

    // Ensure ~/.localdev/config.yaml is valid format per architecture
    if (string.IsNullOrWhiteSpace(projectName) ||
        !System.Text.RegularExpressions.Regex.IsMatch(projectName, @"^[a-z](?:[a-z0-9-]{0,12}[a-z0-9])?$"))
    {
        AnsiConsole.MarkupLine("[red]Invalid project name. Must match: lowercase alphanumeric, up to 14 chars.[/]");
        return;
    }

    Directory.CreateDirectory(localdevDir);

    var configContent = $@"# localdev configuration for {projectName}
# See: https://internal.example.com/localdev#config

project: {projectName}

# Long-running container services
ecs:
  # - name: api
  #   dockerfile: ./Dockerfile
  #   port: 8080
  #   depends_on: []

# Lambda functions (container-based)
# lambdas:
  # - name: process-uploads
  #   dockerfile: ./functions/process-uploads/Dockerfile
  #   handler: app.handler
  #   events:
  #     on-upload:
  #       type: s3
  #       bucket: uploads

# Managed databases
# datastores:
  # - type: aurora-mysql
  #   version: ""8.0""
  #   name: primary-db
  #   schema: ./db/schema.sql

# AWS resources (provisioned in LocalStack)
# resources:
  # s3:
  #   - name: uploads-bucket
  #     param_name: UploadsBucketName
  # sqs:
  #   - name: tasks-queue
  #     dlq: true
  # sns:
  #   - name: events-topic
";

    await File.WriteAllTextAsync(Path.Combine(localdevDir, "config.yaml"),
        configContent.ReplaceLineEndings("\n"));

    AnsiConsole.MarkupLine($"[green]Created .localdev/config.yaml for {projectName}[/]");

    // Generate .dockerignore
    var dockerignorePath = Path.Combine(currentDir, ".dockerignore");
    if (!File.Exists(dockerignorePath))
    {
        var dockerignore = string.Join('\n',
            ".git/",
            ".localdev/",
            "bin/",
            "obj/",
            "node_modules/",
            "vendor/",
            "__pycache__/",
            "*.pyc",
            "target/",
            "build/",
            "dist/",
            ".next/",
            ".venv/",
            ".env",
            ".env.*",
            "*.log") + '\n';

        await File.WriteAllTextAsync(dockerignorePath, dockerignore.ReplaceLineEndings("\n"));
        AnsiConsole.MarkupLine("[green]Created .dockerignore[/]");
    }

    AnsiConsole.MarkupLine("\n[bold]Next steps:[/]");
    AnsiConsole.MarkupLine("  1. Edit .localdev/config.yaml with your services and resources");
    AnsiConsole.MarkupLine("  2. Run [bold]localdev doctor[/] to verify your setup");
    AnsiConsole.MarkupLine("  3. Run [bold]localdev up[/] to start your local environment");
}

// ── Helpers ────────────────────────────────────────────────────

// ── Renderers ──────────────────────────────────────────────────

Panel RenderProgressPanel(List<OrchestratorStep> steps, TimeSpan elapsed)
{
    var tree = new Tree($"[bold]localdev up[/] [dim]({elapsed.TotalSeconds:F1}s)[/]");

    List<OrchestratorStep> snapshot;
    lock (steps) { snapshot = steps.ToList(); }

    foreach (var step in snapshot)
    {
        var icon = step.Status switch
        {
            OrchestratorStepStatus.Done => "[green]✓[/]",
            OrchestratorStepStatus.Running => "[cyan]⣾[/]",
            OrchestratorStepStatus.Failed => "[red]✗[/]",
            _ => "[grey]○[/]"
        };

        var detail = step.Status == OrchestratorStepStatus.Failed
            ? $" [red]{Markup.Escape(step.Detail)}[/]"
            : step.Status == OrchestratorStepStatus.Done
                ? $" [dim]{Markup.Escape(step.Detail)}[/]"
                : $" {Markup.Escape(step.Detail)}";

        tree.AddNode($"{icon} {step.Phase}{detail}");
    }

    return new Panel(tree).Header("Progress").RoundedBorder();
}

// The command catalog is the single source of truth for both the terse
// usage summary and the man-style `help` output, so they never drift.
CommandDoc[] CommandCatalog() =>
[
    new("up", "",
        "Bring this project up; idempotent",
        "Discovers .localdev/config.yaml, starts the shared LocalStack gateway, "
        + "builds images, creates AWS resources, and starts containers in "
        + "dependency order. Waits for every component to become healthy, then "
        + "writes .env (host-facing) and .env.container (in-network) files. "
        + "Re-running only acts on what is missing or has drifted.",
        []),
    new("down", "",
        "Tear this project down",
        "Stops and removes this project's containers and network in reverse "
        + "dependency order, then decrements the shared LocalStack refcount — "
        + "stopping LocalStack once no project is using it. Best-effort: a "
        + "single stuck component never blocks the rest of the teardown.",
        []),
    new("ps", "",
        "Show component status (this project)",
        "Reports each component and resource with its type, running/health "
        + "state, and host port. State is read live from Docker labels.",
        [
            "--all       Show status across all localdev projects",
            "-o json     Emit machine-readable JSON instead of a table",
        ]),
    new("logs", "[component]",
        "Show logs from one or all components",
        "With no component, multiplexes logs from every component in the "
        + "project. Pass a component name to follow just that one.",
        [
            "-f, --follow   Stream new log output as it arrives",
            "--tail <n>     Show only the last <n> lines",
            "--since <t>    Show logs newer than a timestamp or duration",
        ]),
    new("exec", "<component> <cmd>...",
        "Run a command inside a component",
        "Executes a command in a running component's container, attaching an "
        + "interactive TTY when available. Useful for shells, migrations, and "
        + "one-off scripts against the live environment.",
        []),
    new("rebuild", "<component>",
        "Rebuild a component's image and recreate it",
        "Forces a fresh image build for the named component and replaces its "
        + "running container with one from the new image. Other components are "
        + "left untouched.",
        []),
    new("recreate", "",
        "Tear down and bring up — full reset",
        "Equivalent to `down` followed by `up`. Use when you want a clean slate "
        + "without manually sequencing the two commands.",
        []),
    new("doctor", "",
        "Environment health check",
        "Verifies prerequisites — Docker reachability, LocalStack health, and "
        + "config validity — and reports anything that would stop localdev from "
        + "working.",
        []),
    new("clean", "",
        "Remove all localdev-managed Docker artifacts",
        "Removes containers, networks, and images created by localdev across "
        + "all projects. Destructive: anything localdev built is discarded.",
        []),
    new("init", "",
        "Scaffold a new .localdev/config.yaml",
        "Writes a starter .localdev/config.yaml in the current directory so a "
        + "new project can be brought up with minimal editing.",
        []),
    new("help", "[command]",
        "Show this help, or detail for one command",
        "With no argument, prints an overview of every command. Pass a command "
        + "name to see its synopsis, full description, and options.",
        []),
];

void PrintUsage()
{
    AnsiConsole.Write(new Rule("[bold]localdev[/]").LeftJustified());
    AnsiConsole.WriteLine();

    var table = new Table()
        .AddColumn("Command")
        .AddColumn("Description")
        .HideHeaders()
        .Border(TableBorder.None);

    foreach (var doc in CommandCatalog())
    {
        var invocation = string.IsNullOrEmpty(doc.Args)
            ? doc.Name
            : $"{doc.Name} {doc.Args}";
        table.AddRow($"[bold]{Markup.Escape(invocation)}[/]", Markup.Escape(doc.Summary));
    }

    AnsiConsole.Write(table);
    AnsiConsole.WriteLine();
    AnsiConsole.MarkupLine("Run [bold]localdev help <command>[/] for details on a command.");
}

void PrintHelp(string? topic)
{
    var catalog = CommandCatalog();

    // Overview — man-page style: NAME, USAGE, COMMANDS.
    if (string.IsNullOrEmpty(topic))
    {
        AnsiConsole.Write(new Rule("[bold]NAME[/]").LeftJustified());
        AnsiConsole.MarkupLine("  [bold]localdev[/] — spin up local, AWS-mirroring dev environments");
        AnsiConsole.WriteLine();

        AnsiConsole.Write(new Rule("[bold]USAGE[/]").LeftJustified());
        AnsiConsole.MarkupLine("  [bold]localdev[/] <command> [grey][[args]][/]");
        AnsiConsole.WriteLine();

        AnsiConsole.Write(new Rule("[bold]COMMANDS[/]").LeftJustified());
        var table = new Table()
            .AddColumn("Command")
            .AddColumn("Description")
            .HideHeaders()
            .Border(TableBorder.None);

        foreach (var doc in catalog)
        {
            var invocation = string.IsNullOrEmpty(doc.Args)
                ? doc.Name
                : $"{doc.Name} {doc.Args}";
            table.AddRow($"[bold]{Markup.Escape(invocation)}[/]", Markup.Escape(doc.Summary));
        }

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("Run [bold]localdev help <command>[/] for details on a command.");
        return;
    }

    // Per-command detail.
    var key = topic.TrimStart('-').ToLowerInvariant();
    var match = catalog.FirstOrDefault(d => d.Name == key);
    if (match is null)
    {
        AnsiConsole.MarkupLine($"[red]Unknown command: {Markup.Escape(topic)}[/]");
        AnsiConsole.WriteLine();
        PrintHelp(null);
        return;
    }

    var synopsis = string.IsNullOrEmpty(match.Args)
        ? $"localdev {match.Name}"
        : $"localdev {match.Name} {match.Args}";

    AnsiConsole.Write(new Rule("[bold]NAME[/]").LeftJustified());
    AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(match.Name)}[/] — {Markup.Escape(match.Summary)}");
    AnsiConsole.WriteLine();

    AnsiConsole.Write(new Rule("[bold]SYNOPSIS[/]").LeftJustified());
    AnsiConsole.MarkupLine($"  [bold]{Markup.Escape(synopsis)}[/]");
    AnsiConsole.WriteLine();

    AnsiConsole.Write(new Rule("[bold]DESCRIPTION[/]").LeftJustified());
    AnsiConsole.MarkupLine($"  {Markup.Escape(match.Description)}");

    if (match.Options.Length > 0)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Rule("[bold]OPTIONS[/]").LeftJustified());
        foreach (var opt in match.Options)
            AnsiConsole.MarkupLine($"  {Markup.Escape(opt)}");
    }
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

    foreach (var res in state.Resources)
    {
        var status = res.Exists ? "[green]exists[/]" : "[grey]not found[/]";
        table.AddRow(res.Name, res.Type, status, "-");
    }

    if (state.Services.Count == 0 && state.Resources.Count == 0)
        table.AddRow("[grey](nothing running)[/]", "", "", "");

    AnsiConsole.Write(new Rule($"[bold]{state.Project}[/]").LeftJustified());
    AnsiConsole.Write(table);
}

// ── Help model ─────────────────────────────────────────────────

/// <summary>One CLI command's documentation. Drives both the terse usage
/// summary and the man-style `help` output from a single source.</summary>
internal sealed record CommandDoc(
    string Name, string Args, string Summary, string Description, string[] Options);
