# محاكي اختبار قياس المحوسب — Qiyas CBT Simulator

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6.svg)](#)
[![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](#)

<div dir="rtl">

محاكي سطح مكتب مفتوح المصدر لنظام ويندوز (`.NET 8` + `WPF` + `SQLite`) يطابق واجهة وتجربة اختبارات **المركز الوطني للقياس (ETEC / قياس)** المحوسبة باللغة العربية الكاملة (`RTL`)، مصمّم لكسر رهبة الاختبار عبر مطابقة الألوان والتوقيت وآليات التنقل والمراجعة وقفل الأقسام بدقة، مع **استوديو مستقل للمصادر** مدعوم بنماذج ذكاء اصطناعي محلية مدمجة (**Qwen3-VL 2B** للأجهزة الضعيفة/الاقتصادية و**Gemma 4 E2B** للأجهزة المتوسطة والقوية) لاستخراج الأسئلة من ملفات PDF والصور محلياً على جهازك.

</div>

---

## تنويه وإخلاء مسؤولية مهم | Important Disclaimer & Copyright Notice

<div dir="rtl">

> **تنويه مهم (حقوق الملكية الفكرية):**
> - هذا المشروع هو **أداة محاكاة تعليمية مفتوحة المصدر فقط** لمحاكاة بيئة الاختبار المحوسب، وليس تابعاً أو معتمداً من المركز الوطني للقياس أو هيئة تقويم التعليم والتدريب (ETEC).
> - **لا يوزّع هذا المستودع أو الحزمة التنفيذية أي تجميعات أو بنوك أسئلة أو ملفات PDF مملوكة لجهات خارجية أو محمية بحقوق نشر.**
> - يجب على المستخدم توفير واستيراد مصادره وملفاته الدراسية الخاصة التي يملك حق استخدامها بشكل قانوني.
> - الأسئلة القليلة المدمجة مبدئياً هي **أمثلة تجريبية أصلية** كُتبت خصيصاً لعرض آلية عمل المحاكي فور التشغيل.

</div>

> **Legal & Copyright Disclaimer:**
> - This project is strictly an **independent, open-source educational CBT simulator** and is not affiliated with, endorsed by, or connected to ETEC / Qiyas.
> - **No copyrighted question banks, third-party exam PDFs, or proprietary study sources are included or distributed** with this software. Users must obtain and import their own legally acquired study materials.
> - The small set of built-in starter questions consists solely of original synthetic examples created to demonstrate the simulator interface out of the box.

---

## المزايا الرئيسية | Key Features

### 1. محاكي اختبار قياس (`QiyasSimulator.exe`)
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
  - نافذة **المعادلات** الهندسية العائمة القابلة للسحب الآمن داخل حدود الشاشة (في أسفل يمين الشريط السفلي للأقسام الكمية).
  - محرك عرض رياضيات عربي أصلي عبر DirectWrite (`ArabicMathPanel`) مع دعم الكسور والجذور والأسس دون مربعات رموز مفقودة (`□□`).
  - دعم **قسم الاستماع** بتشغيل تلقائي لمرة واحدة فقط (`NAudio`) دون إيقاف أو تقديم أو إعادة.
  - اختصار الطوارئ `Ctrl + Shift + Q` للخروج المبكر بأمان.

### 2. استوديو قياس للمصادر (`QiyasStudio.exe`)
- تطبيق مستقل يشترك تلقائياً في نفس قاعدة بيانات SQLite (`%LOCALAPPDATA%\QiyasSimulator\Data\qiyas.db`) مع محاكي قياس.
- **ذكاء اصطناعي محلي مدمج يراعي جميع الأجهزة (بما فيها الأجهزة الضعيفة):**
  - يكتشف البطاقات الرسومية (المنفصلة والمدمجة الداعمة لـ Vulkan عبر DirectX DXGI) ومواصفات الذاكرة تلقائياً.
  - يوفّر خياراً فائق السرعة وخفيفاً للأجهزة الاقتصادية واللابتوبات الضعيفة (**Qwen3-VL 2B • ١٫٨ جيجابايت**) أسرع بنحو 3 أضعاف، إلى جانب خيارات **Gemma 4 E2B** للأجهزة المتوسطة والقوية.
  - محرك التشغيل المحلي (`llama-server` مع دعم Vulkan + CPU) ومكتبات `_CommonRedist` مدمجة مسبقاً داخل حزمة الإصدار.
- **قراءة ذكية لملفات PDF والصور:**
  - قص تلقائي ذكي لبطاقات الأسئلة وحذف الهوامش الفارغة والبنرات العلوية والسفلية، وتخطي صفحات الغلاف ونماذج الإجابات الفارغة.
  - محرر مراجعة تفاعلي مع قص مباشر للرسوم الهندسية والبيانية قبل الاعتماد في قاعدة البيانات.

---

## التشغيل والبناء | Getting Started

### تشغيل النسخة الجاهزة (Release v0.2)
1. حمّل ملف الإصدار `QiyasSimulator_v0.2_win-x64.zip` من صفحة **Releases** وفك الضغط.
2. شغّل مباشرة عبر ملفات `.exe` في المجلد الرئيسي (بدون ملفات `.bat` وبدون الحاجة لتثبيت `.NET 8`):
   - **`QiyasSimulator.exe`** — لتشغيل محاكي الاختبار.
   - **`QiyasStudio.exe`** — لتشغيل استوديو المصادر واستيراد أسئلتك الخاصة.
3. *(اختياري على نسخ ويندوز الجديدة فقط)* إذا طلب النظام مكتبات Visual C++، شغّل المثبّت المرفق داخل `_CommonRedist\vcredist\vc_redist.x64.exe`.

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

## البنية البرمجية | Solution Architecture

```text
QiyasSimulator.sln
└── src/
    ├── QiyasSimulator.Core/        # Domain models, 6-phase ExamStateMachine, ExamAssembler, MST Router, Telemetry
    ├── QiyasSimulator.Data/        # Local SQLite (WAL + FK), Repositories, Seed Data & Arabic Geometry Asset Generator
    ├── QiyasSimulator.Ingestion/   # Smart PDF/Image Rasterizer, DXGI GPU Profiler, Qwen3-VL / Gemma 4 E2B Runtime, Diagram Cropper
    ├── QiyasSimulator.App/         # Native WPF Arabic RTL Qiyas CBT Simulator (Single-Window)
    └── QiyasSimulator.Studio/      # Standalone Authoring Studio (AI Sourcing, Bank Manager, Blueprint Builder)
```

---

## الترخيص | License

هذا المشروع مفتوح المصدر ومرخّص بموجب **رخصة MIT** — راجع ملف [LICENSE](LICENSE) للتفاصيل الكاملة.

This project is open source and licensed under the **MIT License** — see the [LICENSE](LICENSE) file for details.

---

## المساهمون | Contributors

- **[DrMouse (@yusstupe12)](https://github.com/yusstupe12)** — Project Creator, Direction, UX Testing & Domain Feedback
- **Antigravity (Google DeepMind)** — Architecture, WPF/SQLite Implementation, Psychometric State Machine & Local VLM Ingestion Pipeline
