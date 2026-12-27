using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Api.Domains;
using ProxmoxClient.Core.Models;
using ProxmoxClient.Core.Profiles;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Shared;
using TinyHttpsServer = ProxmoxClient.Core.Tests.ApiParsingTests.TinyHttpsServer;

namespace ProxmoxClient.Core.Tests;

/// <summary>데이터센터 화면의 값 풀기·요청 만들기.</summary>
public sealed class DatacenterTests
{
    /// <summary>'가입 정보' 화면을 통째로 복사해 붙여도 알아본다.</summary>
    [Fact]
    public void JoinInfoCanBePastedWithItsExplanation()
    {
        var encoded = Convert.ToBase64String("""{"ipAddress":"192.168.10.11","fingerprint":"AB:CD","peerLinks":{"0":"10.0.0.1"}}"""u8);
        var info = ProxmoxApiClient.ParseClusterJoinInfo($"주소: 192.168.10.11\n지문: AB:CD\n\n붙여 넣으세요.\n\n{encoded}\n")!;
        Assert.Equal((encoded, "192.168.10.11", "10.0.0.1"), (info.Encoded, info.IpAddress, info.PeerLinks[0]));
        Assert.Null(ProxmoxApiClient.ParseClusterJoinInfo("주소: 192.168.10.11"));
    }

    [Theory]
    [InlineData("disarmed, resource mode: freeze (CRM watchdog released)", "disarmed", "disarmed")]
    [InlineData("pve1 (active, Wed Dec 23 09:00:00 2026)", null, "active")]
    [InlineData("pve1 (active, Wed Dec 23 09:00:00 2026), disarmed", null, "disarmed")]
    [InlineData("pve2 (old timestamp - dead?, Wed Dec 23 09:00:00 2026)", null, "dead")]
    [InlineData("OK", null, "OK")]
    public void HaStateInOneWord(string status, string? armed, string expected)
    {
        var row = new Dictionary<string, string> { ["status"] = status };
        if (armed is not null) row["armed-state"] = armed;
        Assert.Equal(expected, DatacenterTables.HaState(row));
    }

    [Theory]
    [InlineData("idle", "0", "0", "idle")]
    [InlineData("idle", "0", "1", "maintenance queued")]
    [InlineData("idle", "1", "0", "maintenance requested")]
    [InlineData("maintenance mode", "1", "0", "maintenance mode")]
    [InlineData("old timestamp - dead?", "1", "1", "dead")] // 응답이 없다는 것이 먼저다
    public void NodeMaintenanceShowsFromTheRequestOn(string state, string requested, string queued, string expected)
    {
        Assert.Equal(expected, DatacenterTables.HaState(new Dictionary<string, string>
        {
            ["type"] = "lrm", ["status"] = $"pve2 ({state}, Wed Dec 23 09:00:00 2026)", ["maintenance-requested"] = requested,
            ["maintenance-request-queued"] = queued
        }));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("""{"resources":["a","b"],"nodes":["c"]}""", "resources: a|resources: b|nodes: c")]
    [InlineData("""{"resources":"a"}""", "resources: a")]
    public void RuleConflictsAreReadPerField(string? errors, string expected)
    {
        var rule = new Dictionary<string, string> { ["rule"] = "r" };
        if (errors is not null) rule["errors"] = errors;
        Assert.Equal(expected, string.Join('|', HaRuleActions.Conflicts(rule)));
    }

    [Fact]
    public async Task BackupGoesToEveryNodeEvenIfOneRefuses()
    {
        const string upid = "UPID:pve3:0000A1B2:0012C3D4:68E5A6C0:vzdump::root@pam:";
        using var server = TinyHttpsServer.Start(new Dictionary<string, string>
        {
            // pve1 은 대상 게스트가 없고(작업을 만들지 않는다), pve2 는 거절한다
            ["/api2/json/nodes/pve1/vzdump"] = """{"data":"OK"}""",
            ["/api2/json/nodes/pve3/vzdump"] = $$"""{"data":"{{upid}}"}"""
        });
        using var api = Connect(server);

        var runs = await api.RunBackupJobNowAsync(
            new Dictionary<string, string> { ["id"] = "job", ["schedule"] = "21:00", ["storage"] = "nas", ["all"] = "1" },
            ["pve1", "pve2", "pve3"]);

        Assert.Equal(["pve1", "pve2", "pve3"], runs.Select(r => r.Node));
        Assert.Equal(["", "", upid], runs.Select(r => r.Upid));
        Assert.Equal([true, false, true], runs.Select(r => r.Error is null));
        Assert.All(server.Writes, write => Assert.EndsWith("storage=nas&all=1", write));
    }

    [Fact]
    public async Task HaMoveTellsWhatBlocksItAndWhatMovesAlong()
    {
        using var server = TinyHttpsServer.Start(new Dictionary<string, string>
        {
            ["/api2/json/cluster/ha/resources/vm:100/migrate"] = """
                {"data":{"sid":"vm:100","requested-node":"pve2","comigrated-resources":["ct:200","vm:102"],
                 "blocking-resources":[{"sid":"vm:101","cause":"resource-affinity"},{"sid":"vm:100","cause":"node-affinity"}]}}
                """,
            ["/api2/json/cluster/ha/resources/vm:100/relocate"] = """{"data":null}""" // 규칙이 없는 서버(8 이하)
        });
        using var api = Connect(server);

        var move = await api.Ha.MigrateResourceAsync("vm:100", "pve2");
        Assert.Equal([("vm:101", "resource-affinity"), ("vm:100", "node-affinity")], move.Blocking);
        Assert.Equal(["ct:200", "vm:102"], move.Together);

        var old = await api.Ha.RelocateResourceAsync("vm:100", "pve2");
        Assert.Empty(old.Blocking);
        Assert.Empty(old.Together);
    }

    [Theory]
    [InlineData("exact:type=replication,vzdump\nregex:hostname=^pve", "type=replication,type=vzdump", "hostname=^pve")]
    [InlineData("", "", "")]
    public void MatcherFieldsRoundTrip(string lines, string exact, string regex)
    {
        Assert.Equal((exact, regex), MatcherConditions.SplitFields(lines));
        Assert.Equal(lines, MatcherConditions.JoinFields(exact, regex));
    }

    [Theory]
    [InlineData("exact:type=vzdump,other", "Table_Type = Dc2_NotifyType_vzdump, other")]
    [InlineData("exact:custom=vzdump", "custom = vzdump")]
    [InlineData("regex:hostname=^pve", "DcSdn_Hostname ~ ^pve")]
    public void MatcherFieldsAreNamedIfKnown(string condition, string expected)
    {
        Assert.Equal(expected, MatcherConditions.Describe(new Dictionary<string, string> { ["match-field"] = condition }));
    }

    /// <summary>고르는 칸으로 옮기면 뜻이 달라지는 조건은 글자로 고친다.</summary>
    [Fact]
    public void AmbiguousMatcherConditionsStayText()
    {
        Assert.Null(MatcherConditions.SplitFields("exact:type=vzdump\nexact:type=fencing"));
        Assert.Null(MatcherConditions.SplitSchedule("mon..fri 8-12\nsat 9-10"));
        Assert.Null(MatcherConditions.SplitSchedule("fri..mon 8-17"));
        Assert.Null(MatcherConditions.SplitSchedule("mon..fri"));
        Assert.Equal("""{"xor":[{"constant":true}]}""", MatcherConditions.FromExpression("""{"xor":[{"constant":true}]}"""));
    }

    [Theory]
    [InlineData("mon..fri 8-17", "mon,tue,wed,thu,fri", "8-17")]
    [InlineData("mon,wed 08:15-12:35", "mon,wed", "08:15-12:35")]
    [InlineData("8-17", "", "8-17")]
    [InlineData("", "", "")]
    public void MatcherScheduleRoundTrip(string schedule, string days, string time)
    {
        Assert.Equal((days, time), MatcherConditions.SplitSchedule(schedule));
        Assert.Equal(schedule, MatcherConditions.JoinSchedule(days, time));
    }

    [Fact]
    public void MailRecipientsAreSplitButFieldConditionsAreNot()
    {
        var pairs = NotificationsApi.ToPairs(new Dictionary<string, string>
        {
            ["mailto"] = "a@b.c, d@e.f;g@h.i\nj@k.l", ["match-field"] = "exact:type=vzdump,fencing"
        });
        Assert.Equal(["a@b.c", "d@e.f", "g@h.i", "j@k.l", "exact:type=vzdump,fencing"], pairs.Select(p => p.Value));
    }

    [Fact]
    public void WebhookSecretsKeepTheirValueWhenLeftEmpty()
    {
        Assert.Equal("token:\nchannel:", NotificationActions.Webhook.DecodeLines("name=token\nname=channel"));
        Assert.Equal("name=token\nname=key,value=YQ==", NotificationActions.Webhook.EncodeLines("token:\nkey: a", keepEmpty: true));
        Assert.Null(NotificationActions.Webhook.EncodeLines("key: a\nkey: b"));
    }

    [Fact]
    public async Task WebAuthnFillsTheAddressButKeepsTheId()
    {
        static FormField Id(string host) => DatacenterOptionEditors.WebAuthn(host).Fields("", new Dictionary<string, string>())[2];
        static async Task<string> Filled(string id) =>
            (await Id("pve.example.com").Lookup!.Ask(new Dictionary<string, string> { ["id"] = id })).Fill["id"];

        Assert.Equal("pve.example.com", await Filled(""));
        Assert.Equal("old.example.com", await Filled("old.example.com"));
        Assert.Null(Id("192.0.2.1").Lookup);
    }

    [Theory]
    [InlineData("rp=PVE,id=pve.example.com", "pve.example.com", false)]
    [InlineData("rp=PVE,id=pve.example.com", "new.example.com", true)]
    [InlineData("rp=PVE,id=pve.example.com", "", true)]
    [InlineData("", "new.example.com", false)]
    public void ChangingTheWebAuthnIdAsksFirst(string raw, string id, bool asks)
    {
        Assert.Equal(asks, DatacenterOptionEditors.WebAuthn().Warn!(new Dictionary<string, string> { ["rp"] = "PVE", ["id"] = id }, raw) is not null);
    }

    [Theory]
    [InlineData("qemu", "vmid", "100", "vms")]
    [InlineData("lxc", "vmid", "200", "vms")]
    [InlineData("storage", "storage", "nas", "storage")]
    [InlineData("network", "network", "vnet/zone1/vnet0", "network")]
    [InlineData("sdn", "sdn", "zone1", null)]
    [InlineData("qemu", "name", "web", null)]
    public void PoolMembersAreRemovedByKind(string type, string key, string value, string? sent)
    {
        var form = PoolMembers.RemoveForm(new Dictionary<string, string> { ["type"] = type, [key] = value });
        Assert.Equal(sent is null ? null : new Dictionary<string, string> { ["delete"] = "1", [sent] = value }, form);
    }

    [Theory]
    [InlineData("101", null)]
    [InlineData("101,102", "1")]
    public void GuestsLeaveTheirPoolOnlyWhenPicked(string picked, string? allowMove)
    {
        var form = PoolMembers.AddForm([Guest(101), Guest(102, pool: "dev")], picked);
        Assert.Equal(picked, form["vms"]);
        Assert.Equal(allowMove, form.GetValueOrDefault("allow-move"));
    }

    [Theory]
    [InlineData("", "", "vnet/prod/v1")]
    [InlineData("one", "100", "vnet/prod/v1/100")]
    [InlineData("*", "", "vnet/prod/v1/*")]
    public void PoolNetworkNamesTheAllowedTags(string tags, string tag, string sent)
    {
        Assert.Equal(sent, PoolMembers.Network(new Dictionary<string, string> { ["vnet"] = "vnet/prod/v1", ["tags"] = tags, ["tag"] = tag }));
    }

    [Theory]
    [InlineData("", "web")]
    [InlineData("prod/kr", "prod/kr/web")]
    public void PoolIsNamedAfterItsParent(string parent, string sent)
    {
        var form = PoolActions.CreateForm(new Dictionary<string, string> { ["poolid"] = "web", ["parent"] = parent, ["comment"] = "" });
        Assert.Equal(new Dictionary<string, string> { ["poolid"] = sent }, form);
    }

    /// <summary>켜진 채 옮길 수 없는 컨테이너가 있을 때만 알린다.</summary>
    [Theory]
    [InlineData("200", "pve1", true)]
    [InlineData("200", "pve2", false)] // 이미 거기 있다
    [InlineData("100,201", "pve1", false)] // VM 과 꺼진 컨테이너
    public void BulkMigrationWarnsAboutRunningContainers(string picked, string target, bool warns)
    {
        PveResource[] guests = [Guest(100), Guest(200, ResourceKind.Lxc), Guest(201, ResourceKind.Lxc, status: "stopped")];
        var notice = BulkFields.CtRestart(guests).NoticeText!(new Dictionary<string, string> { ["vms"] = picked, ["target"] = target });
        Assert.Equal(warns, notice is not null);

        // 켠 채로 옮기지 않으면 재시작 없이 거절된다
        Assert.Null(BulkFields.CtRestart(guests).NoticeText!(
            new Dictionary<string, string> { ["vms"] = picked, ["target"] = target, ["online"] = "0" }));
    }

    private static PveResource Guest(int id, ResourceKind kind = ResourceKind.Qemu, string? pool = null, string status = "running")
    {
        return new PveResource { Kind = kind, VmId = id, Name = $"g{id}", Node = "pve2", Pool = pool, Status = status };
    }

    private static ProxmoxApiClient Connect(TinyHttpsServer server)
    {
        return new ProxmoxApiClient(new ConnectionProfile
        {
            Name = "test", Host = "127.0.0.1", Port = server.Port, AuthMode = AuthMode.ApiToken, ApiTokenId = "root@pam!test",
            ApiTokenSecret = SecureStringHelper.FromString("secret"), AcceptSelfSignedCertificate = true,
            CertificateThumbprint = server.Thumbprint
        });
    }

    private static Dictionary<string, string> BackupValues(string selection)
    {
        var values = new[] { "vmid", "exclude", "pool", "compress", "notes-template", "keep-all" }.Concat(BackupJobEditor.KeepKeys)
            .ToDictionary(key => key, _ => string.Empty);
        values["selection"] = selection;
        return values;
    }

    [Theory]
    [InlineData("all", "1")]
    [InlineData("exclude", "1")]
    [InlineData("vmid", "0")]
    [InlineData("pool", "0")]
    public void BackupJobTargetsBecomeServerFields(string selection, string all)
    {
        var form = BackupJobEditor.Collect(BackupValues(selection));
        Assert.Equal(all, form["all"]);
        Assert.False(form.ContainsKey("selection"));
        Assert.Equal("zstd", form["compress"]); // PBS 저장소는 압축 칸이 없다
    }

    [Theory]
    [InlineData("exclude", "9000", "exclude")]
    [InlineData("vmid", "100", "vmid")]
    [InlineData("pool", "prod", "pool")]
    [InlineData("all", "1", "all")]
    public void BackupJobTargetsAreReadBack(string key, string value, string expected)
    {
        Assert.Equal(expected, BackupJobEditor.SelectionOf(new Dictionary<string, string> { [key] = value }));
    }

    [Fact]
    public void BackupJobKeepsUnknownPartsOfItsSettings()
    {
        var values = BackupValues("all");
        values["keep-last"] = "3";
        values["keep-weekly"] = "4";
        values["max-workers"] = "8";
        values["fleecing-enabled"] = "1";
        values["fleecing-storage"] = "local-lvm";
        var form = BackupJobEditor.Collect(values, new Dictionary<string, string> { ["performance"] = "max-workers=16,pbs-entries-max=2048" });
        Assert.Equal("keep-last=3,keep-weekly=4", form["prune-backups"]);
        Assert.Equal("max-workers=8,pbs-entries-max=2048", form["performance"]);
        Assert.Equal("enabled=1,storage=local-lvm", form["fleecing"]);
    }

    [Theory]
    [InlineData("{{guestname}}", "{{guestname}}")]
    [InlineData("a\nb", @"a\nb")]
    [InlineData(@"C:\new", @"C:\\new")]
    public void BackupNotesTravelOnOneLine(string notes, string sent)
    {
        Assert.Equal(sent, BackupJobEditor.EscapeNotes(notes));
        Assert.Equal(notes, BackupJobEditor.UnescapeNotes(sent));
    }

    [Theory]
    [InlineData("""{"keep-last":3,"keep-weekly":"4","keep-daily":0}""", "Dc2_keep_last · Dc2_keep_weekly")]
    [InlineData("keep-all=1", "StorageField_KeepAll")]
    [InlineData("", "Dc2_KeepByStorage")]
    public void RetentionInWords(string raw, string expected)
    {
        Assert.Equal(expected, BackupJobDetail.Retention(raw));
    }

    [Theory]
    [InlineData("https", "0", "0")]
    [InlineData("udp", "0", "")]
    public void InfluxCertificateCheckIsNotLeftOffByAnotherProtocol(string protocol, string verify, string expected)
    {
        var form = MonitoringTabs.MetricForm(new Dictionary<string, string>
        {
            ["enable"] = "1", ["influxdbproto"] = protocol, ["verify-certificate"] = verify
        });
        Assert.Equal(expected, form["verify-certificate"]);
        Assert.Equal("0", form["disable"]);
    }

    /// <summary>휴대폰 카드의 일정 — 고르는 칸의 이름이나 요일과 시각으로 풀고, 모르는 꼴은 서버의 글 그대로 둔다.</summary>
    [Theory]
    [InlineData("*/15", "Dc2_Every15")]
    [InlineData("21:00", "Dc2_Daily")]
    [InlineData("*/10", "Dc2_EveryMinutes")]
    [InlineData("*/6:00", "Dc2_EveryHours")]
    [InlineData("sat 02:00", "Dc2_ScheduleAt")]
    [InlineData("mon..fri 23:30", "Dc2_ScheduleAt")]
    [InlineData("mon,wed,fri 6,18:30", "Dc2_ScheduleAt")]
    [InlineData("*/7", "*/7")]
    [InlineData("*/0", "*/0")]
    [InlineData("daily 02:00", "daily 02:00")]
    [InlineData("mon..wed..fri 02:00", "mon..wed..fri 02:00")]
    [InlineData("sat *-1..7 03:00", "sat *-1..7 03:00")]
    [InlineData("", "")]
    public void SchedulesAreReadableIfKnown(string schedule, string expected)
    {
        Assert.Equal(expected, ScheduleField.NameOf(schedule));
    }

    /// <summary>고른 장치를 매핑의 줄로 적는다 — USB 는 노드마다 하나, PCI 는 여럿. 있던 줄의 값과 적어 둔 경로는 지우지 않는다.</summary>
    [Theory]
    [InlineData("pci", "", "0000:01:00.0", "node=pve1,path=0000:01:00.0")]
    [InlineData("pci", "node=pve1,path=0000:01:00.0,id=10de:1c82", "0000:01:00.0", "node=pve1,path=0000:01:00.0,id=10de:1c82")]
    [InlineData("pci", "node=pve1,path=0000:01:00.0", "0000:02:00.0", "node=pve1,path=0000:01:00.0\nnode=pve1,path=0000:02:00.0")]
    [InlineData("usb", "node=pve1,id=046d:c52b\nnode=pve2,id=046d:c52b", "1050:0407", "node=pve1,id=1050:0407\nnode=pve2,id=046d:c52b")]
    [InlineData("dir", "node=pve2,path=/mnt/a", "", "node=pve2,path=/mnt/a\nnode=pve1,path=")]
    [InlineData("dir", "node=pve1,path=/mnt/a", "", "node=pve1,path=/mnt/a")]
    public void PickedDevicesBecomeMappingLines(string kind, string map, string device, string expected)
    {
        Assert.Equal(expected, MappingPicker.AddLine(kind, map, "pve1", device));
    }

    [Fact]
    public void CardWithSeveralFunctionsCanBeMappedWhole()
    {
        Assert.Equal(["0000:01:00", "0000:01:00.0", "0000:01:00.1", "0000:02:00.0"],
            MappingPicker.PciChoices([("0000:01:00.0", "0000:01:00.0 - GPU"), ("0000:01:00.1", "0000:01:00.1 - Audio"), ("0000:02:00.0", "0000:02:00.0 - NIC")])
                .Select(choice => choice.Value));
    }
}
