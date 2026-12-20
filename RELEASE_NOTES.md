# MediaStudio v1.3.0

## v1.3.0 — แก้บั๊กสำคัญ ตัดวิดีโอตรงเวลา และบีบอัดไม่เกินขนาดเป้าหมาย

### แก้ไขบั๊ก
- **เปิดโปรแกรมไม่ขึ้นเมื่อไดรฟ์ของโฟลเดอร์บันทึกหาย**: ตรวจโฟลเดอร์ตอนเริ่มต้น ถ้าใช้ไม่ได้จะกลับไปใช้ `Downloads\MediaStudio` บันทึกค่านั้น และแจ้งเตือน นอกจากนี้ถ้าสร้างโฟลเดอร์ `bin` ข้างโปรแกรมไม่ได้ จะใช้ `%APPDATA%\MediaStudio\bin` แทน
- **ปิดโปรแกรมระหว่างทำงาน**: ถามยืนยันก่อนปิด เมื่อยืนยันจะหยุด FFmpeg และ yt-dlp ลบไฟล์ผลลัพธ์ที่ทำค้างกับโฟลเดอร์ชั่วคราว (ไม่เก็บไฟล์ต้นฉบับที่โหลดมาแล้ว) แล้วจึงปิด การอัปเดตตัวโปรแกรมไม่ถูกถามซ้ำ
- **บีบอัดตามขนาดเป้าหมายแล้วไฟล์เกิน**: หักเสียงและส่วนหัวไฟล์ จำกัด bitrate วัดขนาดจริง และบีบใหม่สูงสุด 4 รอบ หากเป้าเล็กเกินไปหรือยังเกิน จะแจ้งให้ปรับขนาดเป้าหมาย ถ้าอ่านความยาวคลิปไม่ได้จะแจ้งแทนการสมมติว่ายาว 1 วินาที

### ฟีเจอร์ใหม่
- **หน้าตัดวิดีโอแบบ iPhone**: แถบภาพเรียงเป็นฟิล์มพร้อมคลื่นเสียง ที่จับสีเหลืองเลือกช่วงที่เก็บ หัวอ่านสีขาว และปุ่ม ±0.1 วินาทีสำหรับจุดเริ่ม/สิ้นสุด
- **ประวัติดาวน์โหลด**: หน้าใหม่ในแถบข้าง เก็บ 200 รายการล่าสุด ค้นหา เปิดไฟล์ โหลดซ้ำจากลิงก์เดิม และลบ/ล้างประวัติโดยไม่แตะไฟล์
- **เฟดเสียงหน้าตัดเสียง**: ติ๊กเดียวเฟด 20 มิลลิวินาทีที่หัวและท้ายไฟล์ที่บันทึก ลดเสียงคลิกตรงรอยตัด
- **ปุ่มลัด Discord / LINE** ในหน้าแปลงไฟล์: ตั้ง MP4 + บีบอัดตามขนาดเป้าหมายให้ทันที (Discord 20 MB, LINE 100 MB)
- **yt-dlp อัปเดตอัตโนมัติ**: ตรวจตอนเปิดโปรแกรม ตรวจ SHA-256 ก่อนสลับไฟล์ เก็บใน `%APPDATA%\MediaStudio\engines` และเสนออัปเดตเมื่อดาวน์โหลดไม่สำเร็จ ปิดได้ในหน้าตั้งค่า
- **ลิงก์วิดีโอในคลิปบอร์ด**: ขึ้นแถบถามว่าจะโหลดไหมเมื่อกลับมาที่หน้าต่างโปรแกรม ไม่ถามซ้ำลิงก์เดิม ปิดได้ในหน้าตั้งค่า

### ปรับหน้าตาและการใช้งาน
- **ธีม**: โทนสีอุ่นแบบมืดและสว่าง (เลือก ตามระบบ / สว่าง / มืด ได้ในตั้งค่า) พร้อมชุดสีความคมชัดสูง สีทุกจุดมาจากชุดสีกลาง ไม่มีสีฝังในหน้า
- **แถบข้าง**: จัดกลุ่ม "เครื่องมือ" และ "ไฟล์ของฉัน" ตั้งค่าอยู่ล่างสุด เมนูที่เลือกเป็นแถบสีเทา; "ไฟล์ของฉัน" รวมคลังงานกับประวัติดาวน์โหลดเป็นสองแท็บ และประวัติแบ่งกลุ่มวันนี้ / เมื่อวาน / สัปดาห์นี้ / เก่ากว่า
- **แอนิเมชัน**: เปลี่ยนหน้าแบบจางเข้าและเลื่อนขึ้นเล็กน้อย (~0.2 วินาที) ปุ่มยุบเล็กน้อยตอนกด ไม่เล่นเมื่อ Windows ปิดภาพเคลื่อนไหว
- **แถบตัด**: ใช้แถบเดียวกันในตัดวิดีโอและตัดเสียง ที่จับกว้าง 24 px ป้ายเวลาตอนลาก คีย์บอร์ด (Tab/ลูกศร/Home/End) และค่าสำหรับโปรแกรมอ่านหน้าจอ; หน้าตัดวิดีโอวางแถบเต็มความกว้างใต้ตัวอย่าง
- **ดาวน์โหลด**: ดึงข้อมูลลิงก์อัตโนมัติ (กันดึงซ้ำ) ปุ่มลองใหม่ แถบลิงก์ติดด้านบน และเทาความละเอียดที่คลิปไม่มี (ถ้าไม่ทราบขนาด ทุกตัวเลือกยังเปิด)
- **แปลงไฟล์**: บรรทัดสรุปการทำงาน และตัวเลือกขนาดเองพับเป็นส่วนขั้นสูง
- **ตั้งค่า / หน้าแรก**: ตั้งค่าแบ่งเป็นหมวด หน้าแรกเป็นปุ่มเริ่มงานพร้อมไฟล์ล่าสุดที่เปิดได้ทันที; เอากล่อง "วิธีใช้" ออกจากหน้าเครื่องมือและหน้าแรก (คีย์ลัดแสดงเป็นบรรทัดเดียวตอนยังไม่เลือกไฟล์)
- **ช่องเวลาตัดวิดีโอ/ตัดเสียง**: พิมพ์เป็น นาที:วินาที ได้ เช่น `1:30` หรือ `1:02:03.5` (พิมพ์เป็นวินาที `90` ก็ยังได้) กด Enter เพื่อใช้ค่า
- **ทางลัด**: ตั้งค่า > ทางลัดเปิดโปรแกรม สร้างทางลัดบนเดสก์ท็อปหรือเมนู Start ได้ และโปรแกรมถามครั้งเดียวตอนเปิดหลังติดตั้ง (ไม่สร้างอะไรถ้าไม่ติ๊ก) ทางลัดชี้ไปไฟล์โปรแกรมตำแหน่งเดิม ใช้ต่อได้หลังอัปเดตในแอป
- **ธีมมืด**: สีส้มและสีม่วงสว่างขึ้นเล็กน้อยให้ตัวอักษรอ่านง่ายขึ้น (ความต่างสี 4.5:1 ขึ้นไปทุกพื้น)

### ตัดวิดีโอตรงเวลาที่เลือก
- ใช้ smart cut: เข้ารหัสใหม่เฉพาะรอยตัดที่ไม่ตรง keyframe ส่วนที่เหลือและเสียงคัดลอกตรงๆ ถ้าทำไม่ได้จะเข้ารหัสใหม่ทั้งช่วง หรือตัดตาม keyframe เป็นทางเลือกสุดท้ายพร้อมแจ้งว่าอาจยาวกว่าที่เลือก
- คีย์ลัด Space เล่น/หยุดทำงานแม้ปุ่ม `-1 วิ` / `+1 วิ` กำลังถูกโฟกัส

### เอกสาร
- ปรับ README ให้ตรงกับโค้ดปัจจุบัน (การตัดวิดีโอ การบีบอัด พาธ .NET 10 โครงสร้างโปรเจกต์) และเพิ่มคำอธิบายชุดทดสอบใหม่

ไม่เปลี่ยนรูปแบบ `settings.json` หรือ `workspace.json`

---

# MediaStudio v1.2.1

## v1.2.1 — ยกเครื่อง Pro Studio UI, ออกแบบหน้าตัดวิดีโอใหม่ และแก้บัคสำคัญ

### ยกเครื่อง UI ใหม่ทั้งหมด (Pro Studio Dark)
- ปรับโทนสี ระยะห่าง และตัวอักษรใหม่ใน `Themes/StudioResources.xaml` พร้อมรองรับ Mica backdrop และ Status Strip แสดงความพร้อมระบบแบบเรียลไทม์
- เพิ่มแอนิเมชันสลับหน้า (`AnimatedPageTransition`) ให้ลื่นไหลและคมชัด
- หน้า **ดาวน์โหลด** และ **แปลงไฟล์**: เพิ่มป้ายสถานะแยกสี (`รอในคิว`, `กำลังดาวน์โหลด`, `กำลังแปลง`, `เสร็จสมบูรณ์`), แสดง `%` / ความเร็ว / `ETA`, เพิ่ม Dashed Drop Zone ในหน้าแปลงไฟล์ และจัดปุ่มจัดการผลลัพธ์ให้อยู่แถวเดียวกระชับขึ้น
- หน้า **คลังงาน** และ **ตั้งค่า**: เพิ่มป้ายประเภทไฟล์, จัดปุ่มให้กระชับ และปรับข้อความเวอร์ชัน `.NET 10.0`

### ออกแบบหน้าตัดวิดีโอใหม่ (`Trimmer`)
- ปรับสัดส่วนเป็น 55/45 ให้จอแสดงตัวอย่างวิดีโอใหญ่และยืดหยุ่นขึ้น
- เพิ่ม **Playback Scrubber** อิสระใต้จอวิดีโอและปุ่มขยับ `-1 วิ` / `+1 วิ` สำหรับเลื่อนดูคลิปโดยไม่กระทบจุดเริ่ม–สิ้นสุดที่ตั้งไว้
- เพิ่ม **Unified Range Timeline** แถบเดียวที่ลากเส้นจุดเริ่ม/จุดสิ้นสุด/Playhead ได้โดยตรง พร้อมช่องกรอกเวลาตัวเลขและ Progress Bar ระหว่างตัด
- เพิ่มระบบดึงเฟรมและเล่นภาพตัวอย่างสำรองผ่าน FFmpeg (`ExtractPreviewFrameAsync` / `StreamPreviewFramesAsync` 30 FPS) สำหรับไฟล์ที่ `MediaElement` ไม่รองรับ (เช่น MKV, WebM, VP9, AV1) โดยยังเล่นผ่าน Native `MediaElement` เต็มสปีดสำหรับไฟล์ที่รองรับ
- รองรับ Drag & Drop และคีย์ลัด (`Space`, `[`, `]`, `Ctrl+O`) ในหน้าตัดวิดีโอและตัดเสียง

### แก้ไขบัคและเสริมความเสถียร
- แก้บัคตรวจสอบ **NVIDIA NVENC** โดยปรับขนาดเฟรมทดสอบจาก `128x128` เป็น `256x256` ให้ผ่านขนาดขั้นต่ำของการ์ดจอ NVIDIA
- แก้บัคปุ่ม "เริ่มตัดและบันทึกเสียง" ค้าง Disabled หลังโหลดไฟล์สำเร็จ
- ป้องกัน `async void` exception ใน `MainViewModel.OnTransferRequested` และรีเฟรชสถานะไฟล์ผลลัพธ์/คลังงานเมื่อไฟล์ถูกลบภายนอก
- ปรับ `SettingsService.SaveSettings()` ให้เขียนแบบ atomic ผ่านไฟล์ชั่วคราว, ป้องกันการกดดาวน์โหลดลิงก์เดิมซ้ำขณะกำลังโหลด และเพิ่ม timeout 30 วินาทีใน `FFmpegService.GetDurationAsync`
- เพิ่มชุดทดสอบ `Tests/ImprovementRegression.cs`

---

# MediaStudio v1.1.3

## v1.1.3 — ปรับปรุงการดาวน์โหลด ความเสถียร และการใช้ทรัพยากร

## v1.1.2 — ใช้งานง่ายและสม่ำเสมอ

- หน้าดาวน์โหลดจัดเป็นวางลิงก์ ตรวจชื่อ/คุณภาพ/ปลายทาง และเริ่มดาวน์โหลดในหน้าเดียว ข้อมูลเก่าจะใช้เริ่มงานไม่ได้หลังเปลี่ยน URL
- หน้าแปลงแสดงค่าหลักก่อน และแสดงขนาดเป้าหมายเมื่อเปิดบีบอัด MP4/MKV
- ทุกเครื่องมือแสดงและเปลี่ยนโฟลเดอร์กลางได้ใกล้ปุ่มเริ่ม งานที่เริ่มแล้วใช้ปลายทางเดิม และเก็บค่าก่อนหน้าเมื่อบันทึกการตั้งค่าไม่สำเร็จ
- ใช้ “เปิดไฟล์ / เปิดโฟลเดอร์ / ส่งต่อ” ร่วมกัน พร้อมคำแนะนำเมื่อไฟล์ผลลัพธ์หาย
- หน้าต่างต่ำสุด 960×540 DIP เมนูย่ออัตโนมัติเมื่อกว้างต่ำกว่า 1100 DIP และส่วนตั้งค่าเลื่อน/เรียงลงได้
- Home แสดงเครื่องมือและงานล่าสุดก่อนเมื่อระบบพร้อม ทุกเครื่องมือมีวิธีใช้แบบย่อและบริบทของไฟล์ที่ส่งต่อ
- รวมทรัพยากรการออกแบบไว้ใน Themes/StudioResources.xaml คงธีมมืด Fluent โทนฟ้า และไอคอนเดิม

ไม่เปลี่ยนรูปแบบ settings.json หรือ workspace.json และไม่ต้องย้ายข้อมูล ระบบอัปเดตยังเริ่มเมื่อผู้ใช้สั่งเท่านั้น

## ดาวน์โหลดไฟล์ไหนดี

### `MediaStudio-<version>-win-x64.zip`

ไฟล์สำหรับผู้ใช้งานทั่วไปบน Windows 64-bit ภายในมี `MediaStudio.exe` ซึ่งรวม .NET Runtime ไว้แล้ว จึงไม่ต้องติดตั้ง Git, .NET SDK หรือ .NET Runtime

วิธีใช้งาน:

1. ดาวน์โหลดและแตกไฟล์ ZIP ลงในโฟลเดอร์ที่เขียนได้ เช่น Downloads หรือ Documents
2. เปิด `MediaStudio.exe`
3. ในการเปิดครั้งแรก อ่านรายละเอียดแล้วเลือก `ติดตั้งตอนนี้` เพื่อดาวน์โหลด FFmpeg และ yt-dlp

### `MediaStudio-<version>-win-x64.zip.sha256`

ไฟล์ checksum สำหรับตรวจว่า Portable ZIP ดาวน์โหลดมาครบและไม่ถูกเปลี่ยนแปลง ไฟล์นี้ไม่ใช่โปรแกรมและไม่จำเป็นสำหรับการใช้งานทั่วไป

ตรวจสอบด้วย PowerShell:

```powershell
Get-FileHash .\MediaStudio-<version>-win-x64.zip -Algorithm SHA256
```

ค่าที่ได้ต้องตรงกับค่าในไฟล์ `.sha256`

### `Source code (zip)`

ซอร์สโค้ดของรุ่นนี้ในรูปแบบ ZIP ซึ่ง GitHub สร้างให้อัตโนมัติ เหมาะสำหรับนักพัฒนาที่ต้องการอ่าน แก้ไข หรือ build โปรแกรมเอง ไฟล์นี้ไม่มี .NET Runtime และไม่ใช่ Portable app

### `Source code (tar.gz)`

ซอร์สโค้ดเดียวกันในรูปแบบ TAR.GZ เหมาะกับเครื่องมือบน Linux, macOS และงานพัฒนา เนื้อหาโปรเจกต์เหมือนกับ Source code (zip)

## ข้อกำหนดและหมายเหตุ

- รองรับ Windows x64
- ต้องใช้อินเทอร์เน็ตเพื่อเตรียม FFmpeg และ yt-dlp ในครั้งแรก รวมถึงใช้ฟังก์ชันดาวน์โหลดสื่อ
- ควรแตก ZIP ก่อนเปิดโปรแกรม และเก็บโปรแกรมไว้ในโฟลเดอร์ที่ผู้ใช้มีสิทธิ์เขียน
- Windows SmartScreen อาจแสดงคำเตือน เนื่องจากโปรแกรมยังไม่มี code-signing certificate

สำหรับผู้ใช้งานทั่วไป ให้ดาวน์โหลดเฉพาะ `MediaStudio-<version>-win-x64.zip`

### ความเข้ากันได้และหน้าต่าง

- Window minimum constraints adapt to smaller scaled work areas and refresh after
  DPI/display changes. Physical monitor movement remains a manual release check.
- Audio editor controls wrap, and queue containers follow their viewport width.
- Shared typography and spacing resources retain the existing dark appearance.
- Added non-publishing verification CI and expanded simulated layout checks.

### ลดการใช้ทรัพยากรของตัวอย่างเสียงและวิดีโอ

- Pause audio/video previews when leaving the editor or minimizing; press Play
  explicitly to resume. Background conversion, download and trim jobs continue.
- Defer hidden waveform drawing, coalesce peak batches and reuse playhead visuals.
- Acquire audio output only on Play, preserving seek controls before acquisition.
- Audio device initialization failure leaves file trimming available.
- Add hardware-independent preview lifecycle checks and a lightweight test mode.

### ตรวจสอบ GPU และตัวเข้ารหัส

- Validate NVENC with a tiny on-demand encode; cache readiness to avoid repeated
  failed GPU attempts on CPU-only systems.
- Skip probing for GPU-off, audio/GIF and stream-copy jobs.
- Add explicit GPU diagnostics in Settings without changing the saved toggle.
- Report the encoder used and preserve CPU fallback/cancellation behavior.

### ดาวน์โหลดและความปลอดภัย

- Show website/native/output video sizes; downsize larger sources when needed,
  preserve native 854x480/portrait/wide formats, and never upscale.
- Keep complete downloaded originals on resize failure/cancel; publish only
  verified outputs without overwriting existing files. Ignore partial fragments.
- Exclude new tool work while app/component updates run, including Home setup.
- Preserve engine originals during failed rollback and stop validation children
  on cancellation. Check SHA-256 release digests before installing engines.
- Report actual stream encoders; audio-only MP4 avoids GPU probing. Dispose owned
  preview files when the application service provider exits.
- Target .NET 10 LTS, pin SDK/package graph, add live dependency audit CI and
  third-party notice inventory. Upscaling remains a deferred backlog item.
