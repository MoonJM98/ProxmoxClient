using ProxmoxClient.Core.Models;
using ProxmoxClient.Presentation;
using ProxmoxClient.Presentation.Datacenter;
using ProxmoxClient.Presentation.Guest.Tabs;
using ProxmoxClient.Presentation.Shared;

namespace ProxmoxClient.Core.Tests;

/// <summary>권한·인증·방화벽·SDN — 서버 기본값으로 읽는지, 고치지 않은 값을 보내지 않는지.</summary>
public class SecurityTests
{
    private static Dictionary<string, string> Map(params string[] pairs) =>
        pairs.Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);

    [Theory]
    [InlineData("in")]
    [InlineData("out")]
    [InlineData("forward")]
    public void Firewall_card_and_table_use_the_same_word_for_the_direction(string type)
    {
        var column = FirewallRules.Create(null!, FirewallScope.Cluster).Columns.Single(c => c.Key == "type");
        Assert.EndsWith(" · " + column.Format!(type), CardText.FirewallTitle(Map("pos=0", "action=ACCEPT", "type=" + type)));
    }

    [Fact]
    public void Firewall_without_a_setting_uses_the_server_default()
    {
        var unset = Map("digest=abc");
        Assert.True(FirewallScope.ForNode("pve1").IsEnabled(unset));
        Assert.False(FirewallScope.Cluster.IsEnabled(unset));
        Assert.False(FirewallScope.ForGuest(new PveResource { Kind = ResourceKind.Qemu, VmId = 100, Node = "pve1" }).IsEnabled(unset));
        Assert.False(FirewallScope.ForVnet("vnet1").IsEnabled(unset));
    }

    [Fact]
    public void Firewall_setting_wins_over_the_default()
    {
        Assert.False(FirewallScope.ForNode("pve1").IsEnabled(Map("enable=0")));
        Assert.True(FirewallScope.ForVnet("vnet1").IsEnabled(Map("enable=1")));
        Assert.True(FirewallScope.Cluster.IsEnabled(Map("enable=1700000000")));
    }

    [Fact]
    public void Guest_firewall_follows_the_guest_to_another_node()
    {
        var guest = new PveResource { Kind = ResourceKind.Lxc, VmId = 200, Node = "pve1" };
        var scope = FirewallScope.ForGuest(guest);
        Assert.Equal("nodes/pve1/lxc/200/firewall", scope.BasePath);
        guest.Node = "pve2";
        Assert.Equal("nodes/pve2/lxc/200/firewall", scope.BasePath);
    }

    [Fact]
    public void Rule_errors_name_the_column()
    {
        Assert.Equal($"{UiText.T("Sec_DestPort")}: invalid port · other: bad", FirewallRules.Reason("""{"dport":"invalid port","other":"bad"}"""));
        Assert.Equal("not json", FirewallRules.Reason("not json"));
    }

    [Fact]
    public void Rules_cannot_be_switched_or_moved_without_the_right()
    {
        var rules = FirewallRules.Create(null!, FirewallScope.Cluster, canEdit: false);
        Assert.Null(rules.Reorder);
        Assert.Null(rules.Actions);
        Assert.All(rules.Columns, c => Assert.Null(c.Press));
        Assert.Contains(FirewallRules.Create(null!, FirewallScope.Cluster).Columns, c => c.Press is not null);
    }

    [Fact]
    public void Rule_directions_follow_the_place()
    {
        static string Names(FirewallLevel level, bool canForward = true) =>
            string.Join(' ', FirewallRules.Directions(level, canForward).Select(d => d.Item1));

        Assert.Equal("in out", Names(FirewallLevel.Guest));
        Assert.Equal("forward", Names(FirewallLevel.Vnet));
        Assert.Equal("in out forward", Names(FirewallLevel.Node));
        Assert.Equal("in out", Names(FirewallLevel.Datacenter, canForward: false));
    }

    [Theory]
    [InlineData("type=in;action=REJECT;macro=;proto=tcp;sport=;dport=22", null)]
    [InlineData("type=in;action=DROP;macro=;proto=6;sport=;dport=22", null)]
    [InlineData("type=in;action=DROP;macro=;proto=igmp;sport=;dport=", null)]
    [InlineData("type=in;action=DROP;macro=SSH;proto=;sport=;dport=22", null)]
    [InlineData("type=in;action=DROP;macro=;proto=;sport=;dport=22", "FwRule_PortsNeedProto")]
    [InlineData("type=in;action=DROP;macro=;proto=igmp;sport=22;dport=", "FwRule_PortsNeedProto")]
    [InlineData("type=forward;action=REJECT;macro=;proto=;sport=;dport=", "Sec_ForwardNoReject")]
    public void Rule_combinations_the_server_refuses_are_caught(string values, string? problem)
    {
        Assert.Equal(problem, FirewallRules.Problem(Map(values.Split(';'))));
    }

    [Theory]
    [InlineData("igmp", true)]
    [InlineData("ax.25", true)]
    [InlineData("0", true)]
    [InlineData("255", true)]
    [InlineData("256", false)]
    [InlineData("-1", false)]
    [InlineData("tcp udp", false)]
    public void Protocol_is_a_name_or_a_number(string text, bool ok)
    {
        Assert.Equal(ok, FirewallRules.ProtocolProblem(text) is null);
    }

    [Theory]
    [InlineData("icmp", "echo-request", "proto=icmp;icmp-type=echo-request")]
    [InlineData("1", "8", "proto=icmp;dport=8")] // 서버는 프로토콜을 이름으로, 번호로 적은 유형은 포트 칸으로만 받는다
    [InlineData("58", "", "proto=ipv6-icmp")]
    [InlineData("tcp", "echo-request", "proto=tcp")]
    public void Icmp_type_is_sent_the_way_the_server_takes_it(string proto, string type, string sent)
    {
        var values = Map("macro=", $"proto={proto}", $"icmp-type={type}", "sport=", "dport=");
        Assert.Equal(Map(sent.Split(';')), FormHelpers.NonEmpty(FirewallRules.RuleForm(values)));
    }

    [Fact]
    public void Firewall_card_tells_icmp_types_apart()
    {
        Assert.Equal("icmp/echo-request", CardText.FirewallRule(Map("proto=icmp", "icmp-type=echo-request")));
        Assert.Equal("icmp", CardText.FirewallRule(Map("proto=icmp")));
        Assert.Equal("#0 ACCEPT · Sec_FwIn", CardText.FirewallTitle(Map("pos=0", "type=in", "action=ACCEPT")));
    }

    [Theory]
    [InlineData("type=ipset;name=management;ref=+management;scope=dc", "+dc/management")]
    [InlineData("type=alias;name=office;ref=office;scope=guest", "guest/office")]
    [InlineData("type=ipset;name=management;ref=+management", "+management")]
    public void Alias_and_set_names_carry_their_scope(string found, string value)
    {
        Assert.Equal(value, FirewallRules.RefChoice(Map(found.Split(';'))).Item1);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("x", "Common_Enabled")]
    [InlineData("x!oath", "TOTP")]
    [InlineData("ccccccbcgujh", "Common_Enabled")]
    public void User_list_tells_whether_two_factor_is_in_use(string keys, string shown)
    {
        Assert.Equal(shown, TfaState.InUse(keys));
        Assert.Equal(keys == "ccccccbcgujh" ? keys : null, TfaState.KeyIds(keys));
    }

    [Fact]
    public void Paths_for_permissions_cover_both_sdn_shapes()
    {
        var paths = AclChoices.Paths(
        [
            Map("type=node", "node=pve1"), Map("type=qemu", "vmid=100", "name=web"), Map("type=storage", "storage=local", "node=pve1"),
            Map("type=sdn", "sdn=old"), Map("type=network", "network-type=zone", "network=prod"), Map("type=network", "network-type=fabric", "network=fab1")
        ], [Map("zone=prod", "vnet=vnet100", "alias=웹")]).ToDictionary(p => p.Item1, p => p.Item2);

        Assert.Equal("web", paths["/vms/100"]);
        Assert.Equal("DcSdn_Vnet · 웹", paths["/sdn/zones/prod/vnet100"]);
        Assert.Superset(new HashSet<string> { "/", "/nodes/pve1", "/nodes/pve1/certificates", "/storage/local", "/sdn/zones/old", "/sdn/zones/prod", "/sdn/fabrics/fab1" },
            paths.Keys.ToHashSet());
    }

    [Theory]
    [InlineData("root@pam", "users")]
    [InlineData("alice@pve!ci", "tokens")]
    [InlineData("devs", "groups")]
    public void Kind_of_an_acl_target_follows_from_its_id(string id, string parameter)
    {
        Assert.Equal(parameter, AclChoices.Kind(id).Parameter);
    }

    [Fact]
    public void Token_policy_is_read_from_the_datacenter_options()
    {
        Assert.Equal(new TokenPolicy(), TokenPolicy.Parse(""));
        Assert.Equal(new TokenPolicy(7776000, true, true), TokenPolicy.Parse("{\"max-lifetime\":7776000,\"require-privilege-separation\":1}"));
        Assert.Equal(new TokenPolicy(0, true, false, true, true),
            TokenPolicy.Parse("require-expiry=1,disallow-expiry-extension=1,allow-extension-on-regenerate=1"));

        Assert.True(new TokenPolicy(3600).UnderADay);
        Assert.False(new TokenPolicy(86400).UnderADay);
        Assert.False(new TokenPolicy().UnderADay);
    }

    [Theory]
    [InlineData("2027-01-10", false, null)] // 그대로면 정책에 어긋나도 둔다
    [InlineData("2027-01-05", false, null)]
    [InlineData("2027-01-20", false, "Sec_TokenNoExtension")]
    [InlineData("2027-01-20", true, null)]
    [InlineData("2027-02-20", true, "Sec_TokenMax")]
    [InlineData("내일", false, "DcUsers_BadExpire")]
    public void Token_expiry_follows_the_policy(string text, bool regenerate, string? problem)
    {
        var current = new DateTimeOffset(new DateTime(2027, 1, 10, 9, 0, 0)).ToUnixTimeSeconds().ToString();
        var policy = new TokenPolicy(30 * 86400, RequiresExpiry: true, NoExtension: true, ExtendsOnRegenerate: true);

        Assert.Equal(problem, TokenActions.ExpireProblem(policy, Map($"expire={text}", $"regenerate={(regenerate ? 1 : 0)}"), current, new DateTime(2027, 1, 1, 12, 0, 0)));
        Assert.Null(TokenActions.ExpireProblem(new TokenPolicy(), Map("expire=2099-12-31"), current, DateTime.Now));
    }

    [Theory]
    [InlineData("", false, null)] // 비우면 지금 만료 그대로
    [InlineData("600", false, null)]
    [InlineData("6e2", false, null)] // 숫자 칸이 받는 적기
    [InlineData("3600", false, "Sec_TokenNoExtension")]
    [InlineData("3600", true, null)]
    public void Token_expiry_under_a_day_is_set_in_seconds(string seconds, bool regenerate, string? problem)
    {
        var current = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds().ToString();
        var policy = new TokenPolicy(3600, RequiresExpiry: true, NoExtension: true, ExtendsOnRegenerate: true);
        Assert.Equal(problem, TokenActions.ExpireProblem(policy, Map($"seconds={seconds}", $"regenerate={(regenerate ? 1 : 0)}"), current, DateTime.Now));
    }

    [Theory]
    [InlineData(3600, 3540)] // 이 기기의 시계가 조금 빨라도 받아들여지게 1분을 남긴다
    [InlineData(600, 600)]
    public void Token_lifetime_leaves_room_for_a_fast_clock(long seconds, long sent)
    {
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(now.ToUnixTimeSeconds() + sent, new TokenPolicy(3600).End(seconds, now));
    }

    [Fact]
    public void Lock_is_over_after_its_time()
    {
        var now = new DateTime(2027, 1, 1, 12, 0, 0);
        static string Epoch(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds().ToString();

        Assert.Equal("Sec_LockedUntil", TfaState.LockText(Map($"tfa-locked-until={Epoch(now.AddHours(1))}"), now));
        Assert.Null(TfaState.LockText(Map($"tfa-locked-until={Epoch(now.AddHours(-1))}"), now));
        Assert.Equal("Sec_LockedTotp", TfaState.LockText(Map("totp-locked=1"), now));
        Assert.Null(TfaState.LockText(Map("userid=alice@pve"), now));
    }

    [Theory]
    [InlineData("origin=builtin", false, false)]
    [InlineData("origin=modified-builtin", false, true)] // 고친 기본 제공 항목은 지우는 대신 되돌린다
    [InlineData("name=x", true, false)] // 알려 주지 않는 서버에서는 막지 않는다
    public void Built_in_notification_entries_cannot_be_deleted(string row, bool canDelete, bool canReset)
    {
        var actions = NotificationActions.RemoveActions(_ => Task.FromResult(string.Empty));
        Assert.Equal(canReset, actions[0].AppliesTo!(Map(row)));
        Assert.Equal(canDelete, actions[1].AppliesTo!(Map(row)));
    }

    [Fact]
    public void Sdn_row_shows_what_applying_makes_of_it()
    {
        var (changed, changes) = PendingRow.Read(Map("zone=prod", "mtu=1500", "ipam=pve", "bridge=vmbr0", "state=changed",
            """pending={"mtu":9000,"ipam":"deleted","nodes":"pve1"}"""));
        Assert.Equal(Map("zone=prod", "mtu=9000", "ipam=", "bridge=vmbr0", "nodes=pve1", "state=changed"), changed);
        Assert.Equal([("mtu", "1500", "9000"), ("ipam", "pve", ""), ("nodes", "", "pve1")], changes);

        var (created, none) = PendingRow.Read(Map("vnet=dev", "state=new", """pending={"tag":10,"zone":"prod"}"""));
        Assert.Equal(Map("vnet=dev", "state=new", "tag=10", "zone=prod"), created);
        Assert.Empty(none);

        var gone = Map("zone=lab", "nodes=pve2", "state=deleted", "pending={}");
        Assert.Same(gone, PendingRow.Read(gone).Row);
        var applied = Map("zone=lab");
        Assert.Same(applied, PendingRow.Read(applied).Row);
    }

    [Fact]
    public void Sdn_edit_keeps_the_settings_it_does_not_change()
    {
        FormField Field(string key, string initial, FormFieldKind kind = FormFieldKind.Text) => new() { Key = key, LabelKey = key, Initial = initial, Kind = kind };
        var config = Map("zone=prod", "tag=100", "alias=web", "token=secret", "digest=abc");
        FormField[] fields =
        [
            Field("zone", "prod"), Field("tag", "100"), Field("alias", "web"), Field("mac", ""),
            Field("isolate-ports", "0", FormFieldKind.Bool), Field("token", "", FormFieldKind.Password),
            Field("fingerprint", "") // 옛 서버에서는 창에 없는 칸
        ];

        Assert.Equal(Map("zone=prod", "tag=200", "delete=alias"),
            SdnActions.Edited(fields, Map("zone=prod", "tag=200", "alias=", "mac=", "isolate-ports=0", "token="), config));
        Assert.Equal(Map("zone=prod", "tag=100", "alias=web", "isolate-ports=1", "token=new"),
            SdnActions.Edited(fields, Map("zone=prod", "tag=100", "alias=web", "mac=", "isolate-ports=1", "token=new"), config));
    }

    [Theory]
    [InlineData("start-address=10.0.0.5,end-address=10.0.0.9, start-address=10.0.0.20,end-address=10.0.0.29", "10.0.0.5 - 10.0.0.9, 10.0.0.20 - 10.0.0.29")]
    [InlineData("""{"end-address":"10.0.0.9","start-address":"10.0.0.5"}""", "10.0.0.5 - 10.0.0.9")]
    [InlineData("", "")]
    public void Subnet_table_shows_dhcp_ranges_as_from_to(string value, string shown)
    {
        Assert.Equal(shown, SdnActions.SubnetColumns.Single(c => c.Key == "dhcp-range").Format!(value));
    }

    [Theory]
    [InlineData("", "none")]
    [InlineData("acl,entry", "acl;entry")]
    public void Realm_sync_says_what_to_remove_even_if_nothing(string picked, string sent)
    {
        Assert.Equal(sent, RealmActions.SyncForm(Map("scope=both", "enable-new=1", $"remove-vanished={picked}", "dry-run=0"))["remove-vanished"]);
    }

    /// <summary>입력 창에서 확인을 누르면 넘어오는 값 — 처음 값에 고친 칸을 덮는다.</summary>
    private static Dictionary<string, string> RealmChanges(string type, Dictionary<string, string> config, params string[] edits)
    {
        var values = RealmActions.Fields(type, config).Where(f => f.Kind != FormFieldKind.Section).ToDictionary(f => f.Key, f => f.Initial);
        foreach (var (key, value) in Map(edits)) values[key] = value;
        return RealmActions.Changes(type, config, values);
    }

    [Theory]
    [InlineData("server1=a;secure=1", "ldaps")]
    [InlineData("server1=a", "ldap")]
    [InlineData("server1=a;mode=ldap+starttls;secure=1", "ldap+starttls")]
    public void Realm_mode_reads_the_old_setting(string config, string mode)
    {
        Assert.Equal(mode, RealmActions.Fields("ldap", Map(config.Split(';'))).Single(f => f.Key == "mode").Initial);
    }

    [Fact]
    public void Ldap_base_dn_and_user_attribute_can_be_corrected()
    {
        var config = Map("server1=a", "base_dn=dc=example,dc=com", "user_attr=uid");
        var fields = RealmActions.Fields("ldap", config);
        Assert.Equal(["dc=example,dc=com", "uid"], new[] { "base_dn", "user_attr" }.Select(key => fields.Single(f => f.Key == key && f.Required).Initial));
        Assert.Equal(Map("base_dn=ou=people,dc=example,dc=com"), RealmChanges("ldap", config, "base_dn=ou=people,dc=example,dc=com"));
    }

    [Fact]
    public void Openid_realm_shows_only_what_the_server_takes()
    {
        var keys = RealmActions.Fields("openid", null).Select(f => f.Key).ToList();
        Assert.DoesNotContain(keys, key => key.Contains("tfa")); // 2단계 인증은 로그인해 준 곳이 한다
        Assert.Contains("tfa-type", RealmActions.Fields("pam", Map()).Select(f => f.Key));

        // userinfo 조회는 정하지 않으면 켜진 것이다
        var config = Map("issuer-url=https://a", "client-id=b");
        Assert.Empty(RealmChanges("openid", config));
        Assert.Equal("1", RealmActions.Fields("openid", config).Single(f => f.Key == "query-userinfo").Initial);
        Assert.Equal(Map("query-userinfo=0", "audiences=app1,app2"), RealmChanges("openid", config, "query-userinfo=0", "audiences=app1,app2"));
        Assert.Equal(Map("delete=audiences"), RealmChanges("openid", Map("issuer-url=https://a", "client-id=b", "audiences=app1"), "audiences="));
    }

    [Fact]
    public void Realm_edit_sends_only_what_changed()
    {
        Assert.Equal(Map("comment=x"), RealmChanges("ldap", Map("server1=a", "secure=1", "comment=old"), "comment=x"));
        Assert.Equal(Map("comment=x"), RealmChanges("ad", Map("server1=a", "domain=d"), "comment=x"));
        Assert.Equal(Map("case-sensitive=0"), RealmChanges("ad", Map("server1=a", "domain=d"), "case-sensitive=0"));
        Assert.Equal(Map("mode=ldap", "delete=secure"), RealmChanges("ldap", Map("server1=a", "secure=1"), "mode=ldap"));
        Assert.Equal(Map("delete=comment"), RealmChanges("ldap", Map("server1=a", "comment=old"), "comment="));
        Assert.Empty(RealmChanges("openid", Map("issuer-url=https://a", "client-id=b", "client-key=secret")));

        // 연결 확인만 보내면 서버는 바꿀 것이 없다고 거절한다
        Assert.Equal(Map("check-connection=1", "server1=a"), RealmChanges("ldap", Map("server1=a"), "check-connection=1"));
        Assert.Equal(Map("check-connection=1", "comment=x"), RealmChanges("ad", Map("server1=a"), "check-connection=1", "comment=x"));
    }

    [Theory]
    [InlineData("new-option=1,scope=both", "sync-scope=users", "new-option=1,scope=users,enable-new=1")]
    // full·purge 는 remove-vanished 의 옛 이름이다 — 남겨 두면 서버가 끈 것을 거기서 되살린다
    [InlineData("purge=1,scope=both,remove-vanished=acl", "sync-remove-vanished=", "scope=both,enable-new=1")]
    [InlineData("full=1,scope=both,remove-vanished=entry;properties", "sync-remove-vanished=entry", "scope=both,remove-vanished=entry,enable-new=1")]
    public void Realm_sync_defaults_keep_options_the_form_does_not_show(string before, string edit, string sent)
    {
        Assert.Equal(Map($"sync-defaults-options={sent}"),
            RealmChanges("ldap", Map("server1=a", $"sync-defaults-options={before}"), edit));
    }

    [Fact]
    public void Expiry_is_sent_only_when_the_date_changes()
    {
        static string Epoch(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds().ToString();
        var evening = Epoch(new DateTime(2026, 12, 31, 18, 0, 0));

        Assert.Equal("2026-12-31", ExpireDate.Text(evening));
        Assert.Null(ExpireDate.Changed("2026-12-31", evening));
        Assert.Equal("0", ExpireDate.Changed("", evening));
        Assert.Equal(Epoch(new DateTime(2027, 1, 1)), ExpireDate.Changed("2027-01-01", evening));
        Assert.Null(ExpireDate.Changed("", "0"));
        Assert.Null(ExpireDate.Epoch("31.12.2026"));
    }

    [Fact]
    public void Effective_permissions_tell_which_reach_below_the_path()
    {
        var permissions = EffectivePermission.Parse(new Dictionary<string, string>
        {
            ["/vms/100"] = """{"VM.Console":0,"VM.Audit":1}""", ["/"] = """{"Sys.Audit":1}""", ["/pool"] = "{}"
        });
        Assert.Equal([new("/", "Sys.Audit", true), new("/vms/100", "VM.Audit", true), new("/vms/100", "VM.Console", false)], permissions);
    }
}
