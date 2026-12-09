# محاكي اختبار قياس المحوسب — Qiyas CBT Simulator

<div dir="rtl">

محاكي سطح مكتب أصلي لنظام ويندوز (`.NET 8` + `WPF` + `SQLite`) يطابق واجهة وتجربة اختبارات **المركز الوطني للقياس (ETEC / قياس)** المحوسبة باللغة العربية الكاملة (`RTL`)، مصمّم لكسر رهبة الاختبار عبر مطابقة الألوان والتوقيت وآليات التنقل والمراجعة وقفل الأقسام بدقة، مع **استوديو مستقل للمصادر** مدعوم بنموذج ذكاء اصطناعي محلي مدمج (**Gemma 4 E2B**) لاستخراج الأسئلة من ملفات PDF والصور دون الحاجة لأي إعدادات تقنية.

</div>

---

## المزايا الرئيسية | Key Features

### 1. محاكي اختبار قياس (`QiyasSimulator.App`)
- **محاكاة بصرية وسلوكية مطابقة (1:1 Qiyas CBT):**
  - واجهة عربية كاملة من اليمين إلى اليسار (`RTL`) مع أرقام عربية مشرقية (`٠١٢٣٤٥٦٧٨٩`) في جميع العدادات والأسئلة والنتائج.
  - الألوان والتصميم الكلاسيكي لاختبارات قياس (الشريط العلوي والسفلي الأزرق الفولاذي، شريط الأدوات الثانوي، الشاشة المقسومة 50/50، ونافذة تأكيد إنهاء المراجعة).
- **دورة الاختبار الكاملة من 6 مراحل:**
  1. شاشة الترحيب وتجربة الصوت (بمؤقت 10 دقائق يبدأ الاختبار آلياً عند انتهائه).
  2. شاشة بيانات الاختبار والتحقق من اسم المختبر.
  3. الأقسام المؤقتة مع قفل نهائي لكل قسم ومنع الرجوع للأقسام السابقة.
  4. شاشة المراجعة (`مراجعة الكل` / `مراجعة غير المكتمل` / `مراجعة المميز بعلامة`) مع نافذة تأكيد إنهاء المراجعة.
  5. استبيان ما بعد الاختبار.
  6. شاشة إنهاء الاختبار وتقرير تشخيصي مفصّل (تقدير الكمي واللفظي، الأداء حسب الأقسام والمهارات، متوسط زمن السؤال، وتحليل تغيير الإجابات).
- **مزايا القاعة الحقيقية والتدريب المرن:**
  - **وضع المحاكاة الحقيقية:** يطبق كافة القيود الصارمة للقاعة.
  - **وضع التدريب:** يتيح تخطي التعليمات/الاستبيان وتفعيل **المسودة الإلكترونية** (بزر «مسح الكل» فقط لمحاكاة اللوح الإلكتروني في قاعات قياس).
  - نافذة **المعادلات** الهندسية العائمة (في أسفل يمين الشريط السفلي للأقسام الكمية).
  - محرك عرض رياضيات عربي أصلي عبر DirectWrite (`ArabicMathPanel`) مع دعم الكسور والجذور والأسس دون مربعات رموز مفقودة (`□□`).
  - دعم **قسم الاستماع** بتشغيل تلقائي لمرة واحدة فقط (`NAudio`) دون إيقاف أو تقديم أو إعادة.
  - تفعيل إلزامي للتمرير (Scroll-Gating) عند تجاوز طول السؤال أو قطعة الاستيعاب لارتفاع الشاشة.
  - اختصار الطوارئ `Ctrl + Shift + Q` للخروج المبكر بأمان.

### 2. استوديو قياس للمصادر (`QiyasSimulator.Studio`)
- تطبيق مستقل يشترك تلقائياً في نفس قاعدة بيانات SQLite (`%LOCALAPPDATA%\QiyasSimulator\Data\qiyas.db`) مع محاكي قياس.
- **ذكاء اصطناعي محلي مدمج بدون إعداد (`Gemma 4 E2B`):**
  - يتعرف تلقائياً على مواصفات الجهاز (الذاكرة والبطاقة الرسومية) ويقترح أصغر نسخة متوازنة ودقيقة (`UD-Q3_K_XL` / `UD-Q4_K_XL` / `Q5_K_M`).
  - ينزّل المحرك (`llama-server`) والنموذج تلقائياً لمرة واحدة فقط مع دعم إيقاف واستكمال التنزيل، وتشغيل تلقائي على المعالج كخيار احتياطي آمن.
- **قراءة ذكية لملفات PDF والصور:**
  - قص تلقائي ذكي لبطاقات الأسئلة وحذف الهوامش الفارغة والبنرات العلوية والسفلية لرفع وضوح الأسس والكسور والرسوم البيانية.
  - تخطي تلقائي لصفحات الغلاف ونماذج الإجابات الفارغة.
  - محرر مراجعة تفاعلي مع قص مباشر للرسوم الهندسية والبيانية قبل الاعتماد في قاعدة البيانات.
- **إدارة بنك الأسئلة وبناء نماذج الاختبارات:** تعديل وحذف وتصدير/استيراد حزم الأسئلة (`.zip` / `.json`) وإنشاء نماذج اختبارات مخصصة تظهر فوراً في المحاكي.

---

## البنية البرمجية | Solution Architecture

```text
QiyasSimulator.sln
└── src/
    ├── QiyasSimulator.Core/        # Domain models, 6-phase ExamStateMachine, ExamAssembler, MST Router, Telemetry
    ├── QiyasSimulator.Data/        # Local SQLite (WAL + FK), Repositories, Seed Data & Arabic Geometry Asset Generator
    ├── QiyasSimulator.Ingestion/   # Smart PDF/Image Rasterizer, Gemma 4 E2B VLM Client, Embedded Runtime, Diagram Cropper
    ├── QiyasSimulator.App/         # Native WPF Arabic RTL Qiyas CBT Simulator (Single-Window)
    └── QiyasSimulator.Studio/      # Standalone Authoring Studio (Gemma Sourcing, Bank Manager, Blueprint Builder)
```

### التقنيات المستخدمة | Tech Stack
- **C# (.NET 8.0) + WPF** (Native Windows Desktop — zero web wrappers)
- **SQLite** (`Microsoft.Data.Sqlite`, WAL mode, foreign keys enforced)
- **CommunityToolkit.Mvvm** + **Microsoft.Extensions.DependencyInjection**
- **Native DirectWrite `ArabicMathPanel`** + **WpfMath** (advanced LaTeX fallback)
- **NAudio** (single-shot non-scrubbable listening playback)
- **PDFtoImage** (PDFium) + **SixLabors.ImageSharp** + **Embedded `llama.cpp` / Gemma 4 E2B**

---

## التشغيل والبناء | Getting Started

### تشغيل النسخة الجاهزة (Release v0.1)
1. حمّل ملف الإصدار `QiyasSimulator_v0.1_win-x64.zip` من صفحة **Releases**.
2. فك الضغط وافتح:
   - `تشغيل_محاكي_قياس.bat` لتشغيل محاكي الاختبار.
   - `تشغيل_استوديو_المصادر.bat` لتشغيل استوديو المصادر واستيراد الأسئلة.
*(لا يتطلب تثبيت .NET 8 — الحزمة مستقلة بالكامل لنظام Windows 10/11 64-bit.)*

### البناء من الكود المصدري | Build from Source
يتطلب تثبيت [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) على نظام Windows:

```powershell
dotnet build QiyasSimulator.sln -c Release

# Run the Simulator
dotnet run --project src\QiyasSimulator.App\QiyasSimulator.App.csproj -c Release

# Run the Authoring Studio
dotnet run --project src\QiyasSimulator.Studio\QiyasSimulator.Studio.csproj -c Release
```

---

## المساهمون | Contributors

- **[DrMouse (@yusstupe12)](https://github.com/yusstupe12)** — Project Creator, Direction, UX Testing & Domain Feedback
- **Antigravity (Google DeepMind)** — Architecture, WPF/SQLite Implementation, Psychometric State Machine & Gemma 4 E2B Ingestion Pipeline
