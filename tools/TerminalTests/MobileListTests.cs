using ProxmoxClient.Presentation.Shared;
using ProxmoxClient.UI.Services;
using ProxmoxClient.UI.Views.Shared;

/// <summary>휴대폰 목록 카드 — 상태 칩 색 가르기, 볼륨 ID 제목 줄이기.</summary>
public static class MobileListTests
{
    public static void StatusTones(Checker c)
    {
        c.Equal(StatusLevel.Good, StatusChip.LevelOf("OK"), "쿼럼 OK");
        c.Equal(StatusLevel.Good, StatusChip.LevelOf("active"), "서비스 active");
        c.Equal(StatusLevel.Good, StatusChip.LevelOf("PASSED"), "디스크 PASSED");
        c.Equal(StatusLevel.Good, StatusChip.LevelOf("up:active"), "MDS up:active");
        c.Equal(StatusLevel.Error, StatusChip.LevelOf("ERROR: VM quit/powerdown failed"), "오류 문구");
        c.Equal(StatusLevel.Error, StatusChip.LevelOf("failed"), "서비스 failed");
        c.Equal(StatusLevel.Error, StatusChip.LevelOf("old timestamp - dead?"), "HA 응답 없음");
        c.Equal(StatusLevel.Warning, StatusChip.LevelOf("HEALTH_WARN"), "Ceph 경고");
        c.Equal(StatusLevel.Busy, StatusChip.LevelOf("migrate"), "HA 이동 중");
        c.Equal(StatusLevel.Neutral, StatusChip.LevelOf("stopped"), "멈춤은 중립");
        c.Equal(StatusLevel.Neutral, StatusChip.LevelOf(""), "빈 값");
    }

    public static void VolumeTitles(Checker c)
    {
        c.Equal("vzdump-qemu-100-2026_11_03-02_00_00.vma.zst",
            TableFormats.VolumeName("local:backup/vzdump-qemu-100-2026_11_03-02_00_00.vma.zst"), "백업 파일");
        c.Equal("debian-13.iso", TableFormats.VolumeName("nas:iso/debian-13.iso"), "ISO");
        c.Equal("local-lvm:vm-100-disk-0", TableFormats.VolumeName("local-lvm:vm-100-disk-0"), "디스크 볼륨(경로 없음)은 그대로");
        c.Equal("https://acme.example/dir", TableFormats.VolumeName("https://acme.example/dir"), "URL 은 그대로");
        c.Equal("fe80::1/64", TableFormats.VolumeName("fe80::1/64"), "IPv6 CIDR 은 그대로");
        c.Equal("/dev/sda", TableFormats.VolumeName("/dev/sda"), "장치 경로는 그대로");
    }
}
