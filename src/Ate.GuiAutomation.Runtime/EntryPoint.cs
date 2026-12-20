using System.Net;
using System.Text.Json;
using Ate.Components;
using SimpleSharp.Gui.Automation.Client;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Gui;

namespace Ate.GuiAutomation.Runtime;

public sealed class EntryPoint : IGuiAutomationRuntime, IPanelRuntime
{
    IPanelSession IPanelRuntime.Prepare(PanelInstallation install) => new PanelSession(install);

    private const string Station = "gui";
    private static string DefaultConfigurationRoot => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Ate.Net", "gui-automation")
        : "/var/lib/ate.net/gui-automation";
    private readonly string _root;
    private readonly bool _isolated;
    private readonly GuiComponentIdentity _identity;

    public EntryPoint(GuiComponentIdentity identity) : this(identity, DefaultConfigurationRoot, isolated:false) { }

    internal EntryPoint(GuiComponentIdentity identity, string root, bool isolated = false)
    {
        _identity = identity;
        _root = root;
        _isolated = isolated;
    }

    public string Pack(ReadOnlyMemory<byte> source, string projectId, string targetId, string destination)
    {
        if (!GuiConfiguration.IsIdentifier(projectId) || !Path.GetExtension(destination).Equals(".atepkg", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("GUI 工程标识或输出文件名无效。");
        try
        {
            var target = GuiConfiguration.Target(_root, targetId);
            var bytes = source.ToArray();
            var definition = TestPlanJson.Open(bytes);
            var plan = CompilePlan(definition, TestRegistry.Create(new GuiSteps(_ => throw new InvalidOperationException(), target.AllowCapture)), target,
                out var required);
            var package = new GuiPackage("ATE.NET/Gui/1", projectId, target.Alias, bytes, plan.Definition.Id, plan.Definition.Version,
                plan.ContentId, 1, required.Order(StringComparer.Ordinal).ToArray());
            var image = JsonSerializer.SerializeToUtf8Bytes(package, GuiConfiguration.Json);
            if (image.Length > GuiConfiguration.PackageLimit) throw new InvalidDataException();
            var draft = new GuiApproval(GuiConfiguration.Digest(image), projectId, package.Id, package.Version, package.ContentId,
                target.PolicyVersion, package.StepsVersion, new(_identity.ImplementationDigests, StringComparer.Ordinal))
                { Targets = [GuiConfiguration.TargetDigest(target)] };

            var path = Path.GetFullPath(destination);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(image);
                    file.Flush(true);
                }
                File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
            return JsonSerializer.Serialize(draft, GuiConfiguration.Json);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or TestPlanException or InvalidDataException)
        { throw new InvalidOperationException("无法生成 GUI 运行包，请核对目标配置、计划和输出文件。"); }
    }

    public Task<string> InitializeTargetAsync(string targetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var target = GuiConfiguration.Target(_root, targetId);
            if (target.StoreId != null || target.DurableStorageVerified || target.ExclusiveControlVerified)
                throw new InvalidOperationException("已登记的 GUI 目标不能重新初始化。");
            using var journal = new GuiTargetJournal(_root, target, initialize: true, isolated:_isolated);
            journal.Initialize(target.EnrollmentId);
            GuiConfiguration.SetStorageIdentity(_root, targetId, journal.Current.StoreId);
            return Task.FromResult(journal.Current.StoreId);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { throw new InvalidOperationException("无法初始化 GUI 目标，请核对登记及其原始台账。"); }
    }

    public Task<string> InspectRecoveryAsync(string targetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var target = GuiConfiguration.Target(_root, targetId);
            using var journal = new GuiTargetJournal(_root, target, isolated:_isolated);
            var current = journal.Current;
            return Task.FromResult($"{targetId} {current.Stage} {current.Batch:D} {current.Run:D}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { throw new InvalidOperationException("无法核验 GUI 目标原始台账，保持隔离。"); }
    }

    public async Task<int> PreviewAsync(string targetId,CancellationToken cancellationToken)
    {
        var target = GuiConfiguration.Target(_root,targetId);
        using var journal = new GuiTargetJournal(_root,target,isolated:_isolated);
        return await Preview(journal,target,cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> Preview(GuiTargetJournal journal,GuiTarget target,CancellationToken token)
    {
        if (journal.Current.Stage != "Clean" || !target.ExclusiveControlVerified || !target.DurableStorageVerified)
            throw new InvalidOperationException("GUI 目标未完成核验或仍在隔离。");
        await using (var data = new TestDataStore(journal.Store))
        {
            if (data.Hardware.UnknownScope || data.Hardware.Pending().Count != 0)
                throw new InvalidOperationException("GUI 目标存在未决记录。");
            VerifyPrevious(journal,data);
        }
        var approvals = Path.Combine(_root,"approvals");
        GuiConfiguration.VerifyDirectory(approvals);
        var grant = GuiConfiguration.Read<GuiPreview>(Path.Combine(approvals,target.Id+".preview.json"),4096);
        if (grant.Id == Guid.Empty || grant.TargetDigest != GuiConfiguration.TargetDigest(target) ||
            grant.Purpose != "Inspect" || grant.Session != null || grant.Retired ||
            grant.Expires <= DateTimeOffset.UtcNow || target != GuiConfiguration.Target(_root,target.Id))
            throw new InvalidDataException("预览授权或目标已变化。");
        token.ThrowIfCancellationRequested();
        journal.BeginPreview(grant with { Id=Guid.NewGuid() });
        try
        {
            var endpoint = GuiConfiguration.CanonicalEndpoint(target.Endpoint);
            await using var client = endpoint.StartsWith("pipe:",StringComparison.Ordinal)
                ? await AutomationClient.ConnectNamedPipeAsync(endpoint[5..],token).ConfigureAwait(false)
                : await AutomationClient.ConnectAsync(IPEndPoint.Parse(endpoint[6..]),token).ConfigureAwait(false);
            if (client.Application.Id != target.Application || client.Session == null ||
                !client.Capabilities.Operations.ContainsKey("RetireSession"))
                throw new InvalidOperationException("预览目标无法确认会话退场。");
            var windows = await client.ListWindowsAsync(token).ConfigureAwait(false);
            var candidates = windows.Where(w => w.OwnerId == 0 && w.Kind == target.WindowKind &&
                (target.Title == null || w.Title == target.Title)).Take(2).ToArray();
            if (candidates is not [{ InputBlocked:false } window]) throw new InvalidOperationException("预览窗口无法唯一绑定。");
            journal.AttachPreview(new(client.Application.Id,client.Application.ProcessId,client.Application.Backend,
                client.Session.Generation,window.Id));
            if (grant.Expires <= DateTimeOffset.UtcNow) throw new InvalidOperationException("预览授权已过期。");
            int count = (await client.InspectAsync(window.Id,token).ConfigureAwait(false)).Count;
            await client.RetireSessionAsync(CancellationToken.None).ConfigureAwait(false);
            journal.EndPreview();
            return count;
        }
        catch
        {
            if (journal.Current.Stage is "PreviewPending" or "PreviewAttached") journal.HoldPreview();
            throw;
        }
    }

    public async Task<GuiRunDelivery> RunAsync(GuiRunRequest request, CancellationToken cancellationToken)
    {
        if (request.Package.Length is < 1 or > GuiConfiguration.PackageLimit || string.IsNullOrWhiteSpace(request.Serial) || request.Serial.Length > 256)
            throw new ArgumentException("GUI 运行包大小或序列号无效。");
        var image = request.Package.ToArray();
        try
        {
            var target = GuiConfiguration.Target(_root, request.TargetId);
            if (!target.ExclusiveControlVerified || !target.DurableStorageVerified)
                throw new InvalidOperationException("GUI 目标尚未完成控制权限与存储持久性验证。");
            var package = GuiConfiguration.Decode<GuiPackage>(image);
            var approval = GuiConfiguration.VerifyPackage(_root, image, package, target, _identity);
            var admission = new GuiAdmission(Guid.NewGuid(), request.Serial, target, image, approval);
            using var journal = new GuiTargetJournal(_root, target, isolated:_isolated);
            if (request.PreviewFirst) await Preview(journal,target,cancellationToken).ConfigureAwait(false);
            if (GuiConfiguration.Target(_root, request.TargetId) != target ||
                !JsonSerializer.SerializeToUtf8Bytes(approval,GuiConfiguration.Json).AsSpan().SequenceEqual(
                    JsonSerializer.SerializeToUtf8Bytes(GuiConfiguration.VerifyPackage(_root, image, package, target, _identity),GuiConfiguration.Json)))
                throw new InvalidOperationException("目标登记或审批已更新，请重新核对。");
            return await Execute(journal, admission, package, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw new OperationCanceledException("GUI 运行已取消。", cancellationToken); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or TestPlanException)
        { throw new InvalidOperationException("无法核验 GUI 配置、运行包或目标账本，请核对当前目标状态。"); }
    }

    private static async Task<GuiRunDelivery> Execute(GuiTargetJournal journal, GuiAdmission admission,
        GuiPackage package, CancellationToken token)
    {
        if (journal.Current.Stage != "Clean") throw new InvalidOperationException("GUI 目标存在未决运行，请先复核。");
        var submission = new StationSubmission();
        var definition = TestPlanJson.Open(package.Plan);
        var steps = new GuiSteps(Attach, admission.Target.AllowCapture);
        var registry = TestRegistry.Create(steps);
        var plan = CompilePlan(definition, registry, admission.Target, out var required);
        if (!required.SetEquals(package.RequiredOperations))
            throw new InvalidDataException("GUI 运行包能力声明与执行策略不一致。");
        if (plan.ContentId != package.ContentId || definition.Id != package.Id || definition.Version != package.Version)
            throw new InvalidDataException("GUI 计划标识与冻结内容不一致。");

        await using var data = new TestDataStore(journal.Store);
        if (data.Hardware.UnknownScope || data.Hardware.Pending().Count != 0)
            throw new InvalidOperationException("GUI 目标引擎账本存在未决记录，请先复核。");
        VerifyPrevious(journal, data);

        token.ThrowIfCancellationRequested();
        await using var host = new TestEngineHost(registry, data);
        host.ConfigureStation(new(Station, []));
        var options = new TestRunOptions(CampaignId: admission.Batch, Purpose: TestRunPurpose.Diagnostic,
            Report: new("gui", 1, "GUI automation"),
            ReportDirectory: Path.Combine(journal.Root, "reports", admission.Batch.ToString("N")), ReportRequired: true);
        journal.Begin(admission);
        try
        {
            var result = await submission.RunAsync(host, Station, admission.Serial, plan, options, journal.Associate, null, token).ConfigureAwait(false);
            result = await RunData.FinishReportAsync(data, result, options.ReportDirectory!).ConfigureAwait(false);
            if (steps.InputUncertain || data.Hardware.UnknownScope || data.Hardware.Pending().Count != 0 || journal.Current.Stage == "Connecting")
                throw new InvalidOperationException("GUI 目标退场未能确认，保持隔离。");
            var saved = VerifyRun(journal, data);
            if (saved.StationRunId != result.StationRunId || saved.State != result.State || saved.Verdict != result.Verdict ||
                saved.EvidenceComplete != result.EvidenceComplete || saved.Callbacks?.Any(callback => callback.Safety != TestCallbackSafety.SafeRetired) == true)
                throw new InvalidDataException("GUI 运行核验或清理记录异常。");
            var missing = GuiPlan.IncompleteCalls(plan,saved);
            var complete = saved.EvidenceComplete && missing.Count == 0;
            var delivery = new GuiRunDelivery(admission.Batch,saved.State,saved.Verdict,complete);
            journal.Complete(new(saved.State, saved.Verdict, saved.EvidenceComplete)
            { CompleteCalls = missing.Count == 0, DeliveredComplete = complete, ExitCode=delivery.ExitCode, IncompleteCalls=[..missing] });
            return delivery;
        }
        catch
        {
            journal.Hold();
            throw;
        }

        async Task<(AutomationClient, ulong)> Attach(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            journal.Connecting();
            cancellation.ThrowIfCancellationRequested();
            var target = admission.Target;
            var endpoint = GuiConfiguration.CanonicalEndpoint(target.Endpoint);
            var client = endpoint.StartsWith("pipe:", StringComparison.Ordinal)
                ? await AutomationClient.ConnectNamedPipeAsync(endpoint[5..], cancellation).ConfigureAwait(false)
                : await AutomationClient.ConnectAsync(IPEndPoint.Parse(endpoint[6..]), cancellation).ConfigureAwait(false);
            try
            {
                if (client.Application.Id != target.Application || client.Session?.RetiresInput != true ||
                    package.RequiredOperations.Any(op => !client.Capabilities.Operations.ContainsKey(op)) ||
                    package.RequiredOperations.Contains("Capture") && !client.Application.CanCapture ||
                    package.RequiredOperations.Contains("CommitTo") && client.Session.SupportsTargetedText != true)
                    throw new InvalidOperationException("GUI 目标身份或协议能力不匹配。");
                var windows = await client.ListWindowsAsync(cancellation).ConfigureAwait(false);
                var candidates = windows.Where(w => w.Kind == target.WindowKind && w.OwnerId == 0 &&
                    (target.Title == null || w.Title == target.Title)).Take(2).ToArray();
                if (candidates is not [{ InputBlocked: false } window]) throw new InvalidOperationException("GUI 目标窗口无法唯一绑定。");
                journal.Attached(new(client.Application.Id, client.Application.ProcessId, client.Application.Backend, client.Session.Generation, window.Id));
                return (client, window.Id);
            }
            catch { await client.DisposeAsync().ConfigureAwait(false); throw; }
        }
    }

    private static CompiledTestPlan CompilePlan(TestPlanDefinition definition, TestRegistry registry, GuiTarget target,
        out IReadOnlySet<string> required)
    {
        var plan = GuiPlan.Compile(registry, definition);
        required = new HashSet<string>(GuiPlan.RequiredOperations(plan.Definition),StringComparer.Ordinal) { "RetireSession" };
        if (required.Contains("Capture") && !target.AllowCapture)
            throw new InvalidDataException("GUI 运行包能力声明与执行策略不一致。");
        if (definition.Inputs.Any(p => p.Sensitive)) throw new InvalidOperationException("当前 GUI 运行组件未配置敏感端口来源。");
        return plan;
    }

    private static void VerifyPrevious(GuiTargetJournal journal, TestDataStore data)
    {
        if (journal.Current.Run == null) return;
        var saved = VerifyRun(journal, data);
        var admission = journal.Admission!;
        var package = GuiConfiguration.Decode<GuiPackage>(admission.Package);
        var plan = CompilePlan(TestPlanJson.Open(package.Plan),
            TestRegistry.Create(new GuiSteps(_ => throw new InvalidOperationException(),admission.Target.AllowCapture)),admission.Target,out _);
        var missing = GuiPlan.IncompleteCalls(plan,saved);
        if (journal.Current.Completion is not { } receipt || receipt.State != saved.State || receipt.Verdict != saved.Verdict ||
            plan.ContentId != saved.PlanHash || receipt.CompleteCalls != (missing.Count == 0) ||
            !receipt.IncompleteCalls.SequenceEqual(missing) ||
            receipt.ExitCode != new GuiRunDelivery(admission.Batch,saved.State,saved.Verdict,receipt.DeliveredComplete).ExitCode ||
            receipt.DeliveredComplete != (receipt.EvidenceComplete && receipt.CompleteCalls) ||
            receipt.EvidenceComplete && !saved.EvidenceComplete)
            throw new InvalidDataException("GUI 原回执和历史不一致，保持隔离。");
    }

    private static TestRunResult VerifyRun(GuiTargetJournal journal, TestDataStore data)
    {
        if (journal.Admission is not { } admission || journal.Current.Run is not { } id ||
            journal.Current.Batch != admission.Batch || GuiConfiguration.Digest(admission.Package) != admission.Approval.PackageId)
            throw new InvalidDataException("GUI 原包快照或运行关联失效。");
        var run = TestHistory.Open(data, id);
        var approved = admission.Approval;
        if (!approved.Targets.Contains(GuiConfiguration.TargetDigest(admission.Target), StringComparer.Ordinal))
            throw new InvalidDataException("GUI 历史目标与原审批不一致。");
        if (run.Recovery != null || run.State is TestRunState.Corrupt or TestRunState.Interrupted || run.StationRunId != id ||
            run.CampaignId != admission.Batch || run.StationId != Station || run.DutId != admission.Serial || !run.Simulation ||
            run.Purpose != TestRunPurpose.Diagnostic || run.PlanId != approved.PlanId || run.PlanVersion != approved.PlanVersion ||
            run.PlanHash != approved.ContentId)
            throw new InvalidDataException("GUI 历史运行身份或完整性失效。");
        foreach (var artifact in data.Manifest(id).Artifacts.Where(artifact => artifact.Descriptor.Kind == TestDataKind.Screenshot &&
            artifact.State == TestArtifactState.Committed))
        {
            if (artifact.PendingPin || artifact.Descriptor.StationRunId != id) throw new InvalidDataException("GUI 截图关联无效。");
            using var verified = data.OpenArtifact(artifact.ArtifactId);
        }
        return run;
    }
}
