using System.Windows;

namespace MediaStudio.Services;

public interface IConfirmationService
{
    bool ConfirmEngineDownload(bool isRefresh);
    bool ConfirmApplicationUpdate(string currentVersion, string latestVersion);
    void Notify(string title, string message) { }
    bool ConfirmCloseWhileBusy() => true;
    bool ConfirmYtDlpUpdate(string currentVersion, string latestVersion) => false;
    /// <summary>The one-time first-run question about shortcuts; null means "no shortcuts" (also the answer when nothing can be asked).</summary>
    ShortcutChoice? AskShortcuts() => null;
}

public sealed class ConfirmationService : IConfirmationService
{
    public bool ConfirmEngineDownload(bool isRefresh)
    {
        var action = isRefresh ? "ดาวน์โหลดส่วนประกอบใหม่ทั้งหมด" : "ดาวน์โหลดส่วนประกอบที่จำเป็น";
        var detail = isRefresh
            ? "MediaStudio จะดาวน์โหลดส่วนดาวน์โหลดมีเดียและส่วนประมวลผลไฟล์ใหม่ แล้วตรวจสอบก่อนแทนที่ไฟล์เดิม หากไม่สำเร็จจะยังใช้ไฟล์เดิมได้"
            : "MediaStudio ต้องดาวน์โหลดส่วนประกอบสำหรับดาวน์โหลด แปลง และตัดไฟล์ก่อนเริ่มใช้งาน";
        var message = $"ต้องการ{action}หรือไม่?\n\n{detail}\n\nต้องเชื่อมต่ออินเทอร์เน็ต และควรมีพื้นที่ว่างประมาณ 150–250 MB";
        return MessageBox.Show(message, "เตรียมระบบ MediaStudio", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    public void Notify(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public ShortcutChoice? AskShortcuts()
    {
        var window = new MediaStudio.Views.ShortcutPromptWindow();
        if (Application.Current?.MainWindow is { IsLoaded: true } owner && !ReferenceEquals(owner, window)) window.Owner = owner;
        return window.ShowDialog() == true ? window.Choice : null;
    }

    public bool ConfirmCloseWhileBusy() =>
        MessageBox.Show("ยังมีงานดาวน์โหลด แปลง หรือตัดไฟล์ที่กำลังทำงานอยู่\n\nหากปิดโปรแกรมตอนนี้ งานทั้งหมดจะถูกหยุดและไฟล์ที่ทำค้างไว้จะถูกลบ",
            "ปิด MediaStudio?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public bool ConfirmYtDlpUpdate(string currentVersion, string latestVersion) =>
        MessageBox.Show($"ดาวน์โหลดไม่สำเร็จ และมี yt-dlp รุ่นใหม่กว่า ({(string.IsNullOrEmpty(currentVersion) ? "ไม่ทราบรุ่นปัจจุบัน" : currentVersion)} → {latestVersion})\n\nเว็บไซต์เปลี่ยนบ่อย รุ่นเก่าอาจโหลดไม่ได้ ต้องการอัปเดต yt-dlp แล้วลองใหม่หรือไม่?\n\nโปรแกรมจะดาวน์โหลดจาก GitHub ตรวจ SHA-256 แล้วเก็บในโฟลเดอร์ผู้ใช้ ไม่ต้องใช้สิทธิ์ผู้ดูแล",
            "อัปเดต yt-dlp", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes;

    public bool ConfirmApplicationUpdate(string currentVersion, string latestVersion)
    {
        var message = $"ต้องการอัปเดต MediaStudio จากเวอร์ชัน {currentVersion} เป็น {latestVersion} หรือไม่?\n\n" +
                      "โปรแกรมจะดาวน์โหลดและตรวจสอบไฟล์ ปิดตัวเอง แทนที่ไฟล์เดิม แล้วเปิดขึ้นมาใหม่โดยอัตโนมัติ " +
                      "กรุณาบันทึกงานที่กำลังแก้ไขก่อนดำเนินการ";
        return MessageBox.Show(message, "อัปเดต MediaStudio", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}
