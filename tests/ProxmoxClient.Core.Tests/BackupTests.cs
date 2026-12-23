using System.Text.Json;
using ProxmoxClient.Core.Api;
using ProxmoxClient.Core.Models;

namespace ProxmoxClient.Core.Tests;

/// <summary>백업·복원·이전·가져오기 — 서버의 답을 읽고 보낼 값을 만드는 부분.</summary>
public sealed class BackupTests
{
    [Fact]
    public void RetentionRulesAndLimit()
    {
        var rules = RetentionRules.Parse("keep-last=3,keep-weekly=2,keep-daily=0");
        Assert.Equal([("keep-last", 3), ("keep-weekly", 2)], rules.Items);
        Assert.Equal(5, rules.Limit);
    }

    [Theory]
    [InlineData("keep-all=1")]
    [InlineData("")]
    [InlineData(null)]
    public void KeepingEverythingHasNoLimit(string? rules)
    {
        Assert.Equal(0, RetentionRules.Parse(rules).Limit);
    }

    [Fact]
    public void VmBackupConfigKnowsTheStorages()
    {
        var config = BackupConfig.Parse("""
            #name: 설명에 적힌 이름
            name: web-01
            scsi0: local-lvm:vm-100-disk-0,size=32G
            #qmdump#map:scsi0:drive-scsi0:local-lvm:raw:
            #qmdump#map:scsi1:drive-scsi1::raw:

            [옛 스냅숏]
            name: old
            """);
        Assert.Equal("web-01", config["name"]);
        Assert.Equal(string.Empty, config["cores"]);
        Assert.Equal(["local-lvm", string.Empty], config.DiskStorages); // /dev/… 를 붙인 디스크는 저장소가 없다
        Assert.Equal(string.Empty, config.RootStorage);
    }

    [Theory]
    [InlineData("rootfs: local-lvm:vm-200-disk-0,size=8G", "local-lvm")]
    [InlineData("rootfs: volume=nas:200/vm-200-disk-0.raw,size=8G", "nas")]
    [InlineData("rootfs: /dev/sdb1", "")]
    [InlineData("hostname: dns", "")]
    public void CtBackupConfigKnowsTheRootStorage(string text, string storage)
    {
        Assert.Equal(storage, BackupConfig.Parse(text).RootStorage);
    }

    [Theory]
    [InlineData("memory: 4096\nmeta: creation-qemu=9.2.0,ctime=1700000000,uid=9b3c0f3e-5f0a", "4096", "9b3c0f3e-5f0a")]
    [InlineData("memory: current=2048\nmeta: creation-qemu=9.2.0,ctime=1700000000", "2048", "")]
    [InlineData("hostname: dns", "", "")]
    public void BackupConfigKnowsMemoryAndGuest(string text, string memory, string uid)
    {
        var config = BackupConfig.Parse(text);
        Assert.Equal((memory, uid), (config.Memory, config.Uid));
    }

    [Fact]
    public void ImportedDisksAreCopiedFromTheirVolumes()
    {
        // 서버가 주는 모양. scsi1 은 API 설명서에 적힌 모양이고, efidisk0 은 옮길 수 없다는 표시다
        using var answer = JsonDocument.Parse("""
            {
              "create-args": { "name": "web-01", "memory": 4096, "bios": "ovmf", "ide2": "none,media=cdrom" },
              "disks": {
                "scsi0": { "volid": "esxi:ha-datacenter/ds1/web-01/web-01.vmdk", "size": 34359738368 },
                "scsi1": "esxi:ha-datacenter/ds1/web-01/data.vmdk",
                "efidisk0": 1
              },
              "net": { "net0": { "model": "e1000e", "macaddr": "00:50:56:aa:bb:cc" }, "net1": {} },
              "warnings": [{ "type": "efi-state-lost", "key": "bios", "value": "ovmf" }, { "type": "guest-is-running" }]
            }
            """);
        var meta = ImportMetadata.Parse(answer.RootElement);
        Assert.Equal(new ImportDisk("esxi:ha-datacenter/ds1/web-01/web-01.vmdk", 34359738368), meta.Disks["scsi0"]);
        Assert.Equal(new ImportDisk("esxi:ha-datacenter/ds1/web-01/data.vmdk", null), meta.Disks["scsi1"]);
        Assert.False(meta.Disks.ContainsKey("efidisk0"));
        Assert.Equal([new ImportWarning("efi-state-lost", "bios", "ovmf"), new ImportWarning("guest-is-running", "", "")], meta.Warnings);

        Assert.Equal(new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["vmid"] = "120", ["name"] = "web-new", ["memory"] = "4096", ["bios"] = "ovmf", ["ide2"] = "none,media=cdrom",
            ["cpu"] = "x86-64-v2-AES",
            ["scsi0"] = "local-lvm:0,import-from=esxi:ha-datacenter/ds1/web-01/web-01.vmdk",
            ["scsi1"] = "local-lvm:0,import-from=esxi:ha-datacenter/ds1/web-01/data.vmdk",
            ["efidisk0"] = "local-lvm:1,efitype=4m",
            ["net0"] = "e1000e=00:50:56:aa:bb:cc,bridge=vmbr0", ["net1"] = "vmxnet3,bridge=vmbr0"
        }, new SortedDictionary<string, string>(ImportPlan.BuildCreateForm(meta, 120, " web-new ", "local-lvm", "vmbr0"), StringComparer.Ordinal));

        // 파일로 두는 저장소는 형식을 적는다 — 원본의 vmdk 를 따라가면 스냅숏을 찍을 수 없다
        var files = ImportPlan.BuildCreateForm(meta, 120, "", "local", "vmbr0", "qcow2");
        Assert.Equal("local:0,import-from=esxi:ha-datacenter/ds1/web-01/web-01.vmdk,format=qcow2", files["scsi0"]);
        Assert.Equal("local:1,efitype=4m,format=qcow2", files["efidisk0"]);
    }

    [Fact]
    public void VmMigrationCheckKeepsEachReason()
    {
        using var answer = JsonDocument.Parse("""
            {
              "running": 1, "allowed_nodes": ["pve2"], "has-dbus-vmstate": 1,
              "not_allowed_nodes": {
                "pve2": {},
                "pve3": { "unavailable_storages": ["local-zfs", "ssd"], "unavailable-resources": ["hostpci0:gpu"] },
                "pve4": {
                  "blocking-ha-resources": [{ "sid": "vm:100", "cause": "resource-affinity" }],
                  "guest-identity-unsupported": { "version": "9.1.4", "required-version": "9.3" },
                  "new-reason": ["a", "b"]
                }
              },
              "local_disks": [
                { "volid": "local-lvm:vm-101-disk-0", "size": 34359738368, "cdrom": 0 },
                { "volid": "local-lvm:vm-101-disk-1", "is_unused": 1 },
                { "volid": "local-lvm:vm-101-cloudinit", "cdrom": 1 },
                { "volid": "local:iso/debian.iso", "cdrom": 1 }
              ],
              "local_resources": ["usb0", "hostpci0"], "mapped-resources": ["hostpci0"],
              "mapped-resource-info": { "hostpci0": { "name": "gpu" }, "hostpci1": { "name": "vgpu", "live-migration": 1 } },
              "dependent-ha-resources": ["vm:102"]
            }
            """);
        var check = MigrationCheck.Parse(answer.RootElement);
        Assert.True(check is { Running: true, CanKeepConnections: true });
        Assert.Equal(["pve3", "pve4"], check.Obstacles.Keys);
        Assert.Equal(["local-zfs", "ssd"], check.Obstacles["pve3"].Storages);
        Assert.Equal(["hostpci0:gpu"], check.Obstacles["pve3"].Mappings);
        Assert.Equal([("vm:100", "resource-affinity")], check.Obstacles["pve4"].HaResources);
        Assert.Equal(("9.1.4", "9.3"), check.Obstacles["pve4"].Identity);
        Assert.Equal([("new-reason", "a, b")], check.Obstacles["pve4"].Others);
        Assert.Equal([new MigrationDisk("local-lvm:vm-101-disk-0", 34359738368, false), new MigrationDisk("local-lvm:vm-101-disk-1", 0, true)], check.LocalDisks);
        Assert.Equal(["local:iso/debian.iso"], check.LocalCds);
        Assert.Equal(["usb0"], check.LocalResources);
        Assert.Equal(["hostpci0"], check.OfflineResources);
        Assert.Equal(["vm:102"], check.DependentResources);
    }

    /// <summary>CT 의 응답은 이름이 하이픈이고 디스크 정보가 없다.</summary>
    [Fact]
    public void CtMigrationCheckKeepsEachReason()
    {
        using var answer = JsonDocument.Parse("""
            {
              "running": true, "allowed-nodes": ["pve1"],
              "not-allowed-nodes": {
                "pve1": {},
                "pve3": { "blocking-ha-resources": [{ "sid": "ct:200", "cause": "node-affinity" }] },
                "pve4": { "guest-identity-unsupported": { "version": "9.0.10", "required-version": "9.3" } }
              },
              "dependent-ha-resources": ["ct:201"]
            }
            """);
        var check = MigrationCheck.Parse(answer.RootElement);
        Assert.True(check.Running);
        Assert.Equal(["pve3", "pve4"], check.Obstacles.Keys);
        Assert.Equal([("ct:200", "node-affinity")], check.Obstacles["pve3"].HaResources);
        Assert.Equal(("9.0.10", "9.3"), check.Obstacles["pve4"].Identity);
        Assert.Equal(["ct:201"], check.DependentResources);
        Assert.Empty(check.LocalDisks);
    }

    /// <summary>백업 서버(PBS)의 작업 ID 는 시각 앞에 칸이 하나 더 있다 — 검증한 시각을 여기서 읽는다.</summary>
    [Theory]
    [InlineData("UPID:pve1:000A1B2C:0123ABCD:65F0A1B2:vzdump:100:root@pam:", "vzdump", "100")]
    [InlineData(@"UPID:pbs:00000A3B:00000C4D:00000002:65F0A1B2:verificationjob:main\x3av-1:root@pam:", "verificationjob", @"main\x3av-1")]
    public void TaskIdsOfBothServers(string upid, string type, string id)
    {
        var task = ProxmoxApiClient.ParseUpid(upid);
        Assert.Equal((type, id, "root@pam"), (task.Type, task.Id, task.User));
        Assert.Equal(new DateTime(2024, 3, 12, 18, 40, 50, DateTimeKind.Utc), task.StartTimeUtc);
    }
}
