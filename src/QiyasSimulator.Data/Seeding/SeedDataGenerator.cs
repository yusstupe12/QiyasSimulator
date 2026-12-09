using QiyasSimulator.Core.Enums;
using QiyasSimulator.Core.Interfaces;
using QiyasSimulator.Core.Models;

namespace QiyasSimulator.Data.Seeding;

public sealed class SeedDataGenerator
{
    private readonly IQuestionBankRepository _questionRepo;
    private readonly IBlueprintRepository _blueprintRepo;
    private readonly SampleAssetGenerator _assetGenerator;

    public SeedDataGenerator(
        IQuestionBankRepository questionRepo,
        IBlueprintRepository blueprintRepo,
        SampleAssetGenerator assetGenerator)
    {
        _questionRepo = questionRepo;
        _blueprintRepo = blueprintRepo;
        _assetGenerator = assetGenerator;
    }

    public async Task SeedIfEmptyAsync(CancellationToken ct = default)
    {
        var assets = _assetGenerator.EnsureSeedAssets();

        int existingCount = await _questionRepo.GetQuestionCountAsync(ct);
        if (existingCount > 0)
            return;

        // 1. Authentic Qiyas Reading Comprehension Passage (multi-paragraph for realistic scroll-gating)
        var readingStimulus = new Stimulus
        {
            Type = StimulusType.ReadingPassage,
            Title = "الخط العربي وتطوره الحضاري",
            ContentArabic =
                "يُعد الخط العربي أحد أبرز الفنون الإسلامية التي جمعت بين الوظيفة التوثيقية والجمال التشكيلي، فقد نشأ من الكتابة النبطية المتأخرة في شمال الجزيرة العربية ثم ازدهر مع نزول القرآن الكريم واتساع رقعة الدولة الإسلامية. ومع تنوع الأقاليم والمدارس، برزت خطوط متعددة لكل منها خصائصه الهندسية واستخداماته الوظيفية.\n\n" +
                "كان الخط الكوفي أول الخطوط التي حظيت بالعناية الفائقة في كتابة المصاحف والنقوش المعمارية، لما يتسم به من صلابة هندسية واستقامة واضحة تمنحه هيبة بصرية على جدران المساجد والمآذن. غير أن الحاجة إلى السرعة في التدوين الإداري والعلمي دفعت الخطاطين إلى ابتكار خطوط أكثر ليونة ومرونة في حركة القلم.\n\n" +
                "ومع حلول العصر العباسي، أحدث الوزير الخطاط ابن مقلة ثورة منهجية حين وضع قواعد «الخط المنسوب»، فجعل النقطة المعينة برأس القلم وحدة قياس دقيقة لضبط ارتفاع الألف وانحناءات الحروف وتناسق المسافات بينها. ثم جاء ابن البواب وياقوت المستعصمي ليطورا هذه القواعد ويبلغا بها ذروة الإتقان في خطوط النسخ والثلث والمحقق.\n\n" +
                "ولم يقتصر أثر الخط العربي على الكتب والمخطوطات، بل امتد إلى المسكوكات النقدية والأواني المعدنية والمنسوجات والعمارة الإسلامية، حتى أصبح لغة بصرية موحدة تعكس الهوية الثقافية للأمة. كما أسهمت المدارس العثمانية والفارسية لاحقاً في إثراء هذا الفن بخطوط جديدة كالرقعة والديواني والنستعليق.\n\n" +
                "وفي العصر الحديث، استعاد الخط العربي حضوره بقوة في التصميم الطباعي والهويات البصرية الرقمية، حيث يجتهد المصممون في المواءمة بين أصالة القواعد التراثية ومتطلبات الشاشات الحديثة، لتبقى هذه الحروف جسراً حياً يربط الماضي العريق بالمستقبل المعاصر."
        };
        await _questionRepo.SaveStimulusAsync(readingStimulus, ct);

        // 2. Listening Sample Stimulus
        var listeningStimulus = new Stimulus
        {
            Type = StimulusType.AudioClip,
            Title = "مقطع استماع تدريبي",
            ContentArabic = "استمع جيداً للمقطع الصوتي (يُشغَّل تلقائياً مرة واحدة فقط بدون إيقاف أو إعادة)، ثم أجب عن الأسئلة المرتبطة به.",
            MediaPath = assets.ListeningAudioPath,
            PreReadSeconds = 10
        };
        await _questionRepo.SaveStimulusAsync(listeningStimulus, ct);

        // 3. Quantitative Questions (Eastern Arabic digits & Arabic variables س، ص، ط، نق)
        var quantQuestions = new List<Question>
        {
            CreateQ("كمي", "هندسة", 2, -0.4, "أسئلة الاختيار من متعدد",
                "استعن بالشكل الهندسي المجاور لحساب قيمة المجهول.",
                "في المثلث القائم الزاوية المقابل، إذا كان طول الوتر يساوي $١٢$ والزاوية المقابلة للضلع $س$ تساوي $٣٠^\\circ$، فما قيمة $س$؟",
                assets.TrianglePath, "ب",
                "في المثلث الثلاثيني الستيني $(٣٠^\\circ - ٦٠^\\circ - ٩٠^\\circ)$، الضلع المقابل للزاوية $٣٠^\\circ$ يساوي نصف الوتر: $س = \\frac{١٢}{٢} = ٦$.",
                ("أ", "$٤$"), ("ب", "$٦$"), ("ج", "$٦\\sqrt{٣}$"), ("د", "$٨$")),

            CreateQ("كمي", "هندسة", 4, 0.9, "أسئلة الاختيار من متعدد",
                "احسب مساحة المنطقة المظللة بدلالة ط.",
                "دائرة نصف قطرها $٦$ رُسم بداخلها مربع تمس رؤوسه محيط الدائرة كما في الشكل. ما مساحة المنطقة المظللة؟",
                assets.CirclePath, "أ",
                "مساحة الدائرة $= ط \\times ٦^٢ = ٣٦ط$. قطر المربع $= ١٢$، إذن مساحته $= \\frac{١٢^٢}{٢} = ٧٢$. المنطقة المظللة $= ٣٦ط - ٧٢$.",
                ("أ", "$٣٦ط - ٧٢$"), ("ب", "$٣٦ط - ٣٦$"), ("ج", "$١٢ط - ٧٢$"), ("د", "$٧٢ - ٣٦ط$")),

            CreateQ("كمي", "هندسة", 2, -0.3, "أسئلة الاختيار من متعدد",
                "المستقيمان الأفقيان في الشكل متوازيان ويقطعهما مستقيم قاطع.",
                "في الشكل المجاور، إذا كانت الزاوية المنفرجة تساوي $١١٥^\\circ$، فما قياس الزاوية الحادة $س$؟",
                assets.ParallelPath, "ج",
                "الزاويتان متكاملتان بين مستقيمين متوازيين، لذا $س = ١٨٠^\\circ - ١١٥^\\circ = ٦٥^\\circ$.",
                ("أ", "$٥٥^\\circ$"), ("ب", "$١١٥^\\circ$"), ("ج", "$٦٥^\\circ$"), ("د", "$٧٥^\\circ$")),

            CreateQ("كمي", "هندسة", 3, 0.2, "أسئلة الاختيار من متعدد",
                "الشكل الخارجي مستطيل أبعاده موضحة بالرسم.",
                "مستطيل طوله $١٠$ وعرضه $٦$، رُسم بداخله مثلث مظلل قاعدته ضلع المستطيل ورأسه على الضلع المقابل. ما مساحة المثلث المظلل؟",
                assets.CompositePath, "ب",
                "مساحة المثلث $= \\frac{١}{٢} \\times ١٠ \\times ٦ = ٣٠$.",
                ("أ", "$٢٠$"), ("ب", "$٣٠$"), ("ج", "$٤٠$"), ("د", "$٦٠$")),

            CreateQ("كمي", "جبر", 1, -1.0, "أسئلة الاختيار من متعدد",
                "اختر الإجابة الصحيحة التي تحقق المعادلة الجبرية.",
                "إذا كان $٣س + ٧ = ٢٢$، فما قيمة $٢س - ١$؟",
                null, "ج",
                "بطرح $٧$ من الطرفين: $٣س = ١٥$ ومنها $س = ٥$. إذن $٢(٥) - ١ = ٩$.",
                ("أ", "$٥$"), ("ب", "$٧$"), ("ج", "$٩$"), ("د", "$١١$")),

            CreateQ("كمي", "جبر", 3, 0.3, "أسئلة الاختيار من متعدد",
                "استخدم المتطابقات التربيعية لحل المسألة بسرعة.",
                "إذا كان $س + ص = ٨$ وكان $س ص = ١٥$، فما قيمة $س^٢ + ص^٢$؟",
                null, "أ",
                "$(س + ص)^٢ = س^٢ + ٢س ص + ص^٢$، وبالتعويض: $٦٤ = س^٢ + ص^٢ + ٣٠$ إذن $س^٢ + ص^٢ = ٣٤$.",
                ("أ", "$٣٤$"), ("ب", "$٤٩$"), ("ج", "$٦٤$"), ("د", "$٩٤$")),

            CreateQ("كمي", "جبر", 4, 0.8, "أسئلة الاختيار من متعدد",
                "بسّط القوى الأسية باستخدام قوانين الأسس.",
                "ما قيمة التعبير $\\frac{٢^{١٠} + ٢^{١٠}}{٢^٩}$؟",
                null, "د",
                "$٢^{١٠} + ٢^{١٠} = ٢ \\times ٢^{١٠} = ٢^{١١}$، وبالقسمة على $٢^٩$ نحصل على $٢^٢ = ٤$.",
                ("أ", "$١$"), ("ب", "$٢$"), ("ج", "$٣$"), ("د", "$٤$")),

            CreateQ("كمي", "جبر", 5, 1.4, "أسئلة الاختيار من متعدد",
                "حل المعادلة الجذرية مع التحقق من صحة الناتج.",
                "إذا كان $\\sqrt{س + ٥} = س - ١$، فما قيمة $س$ الحقيقية؟",
                null, "ب",
                "بتربيع الطرفين: $س + ٥ = س^٢ - ٢س + ١$ ومنها $س^٢ - ٣س - ٤ = ٠$، فيكون $س = ٤$ (والقيمة $-١$ مرفوضة).",
                ("أ", "$١$"), ("ب", "$٤$"), ("ج", "$٥$"), ("د", "$-١$")),

            CreateQ("كمي", "حساب", 1, -0.9, "أسئلة الاختيار من متعدد",
                "اقرأ المعطيات النسبية بعناية قبل الحساب.",
                "اشترى طالب كتاباً بسعر $٨٠$ ريالاً بعد خصم نسبته $٢٠\\%$ من السعر الأصلي. ما السعر الأصلي للكتاب؟",
                null, "ج",
                "السعر بعد الخصم يمثل $٨٠\\%$ من السعر الأصلي، إذن السعر الأصلي $= \\frac{٨٠ \\times ١٠٠}{٨٠} = ١٠٠$ ريال.",
                ("أ", "$٩٦$ ريالاً"), ("ب", "$٩٠$ ريالاً"), ("ج", "$١٠٠$ ريال"), ("د", "$١٢٠$ ريالاً")),

            CreateQ("كمي", "حساب", 2, -0.2, "أسئلة الاختيار من متعدد",
                "استخدم علاقة السرعة والمسافة والزمن.",
                "تقطع سيارة مسافة $٢٤٠$ كم في $٣$ ساعات. كم ساعة تحتاج لقطع مسافة $٤٠٠$ كم بنفس السرعة المتوسطة؟",
                null, "ب",
                "السرعة $= \\frac{٢٤٠}{٣} = ٨٠$ كم/ساعة. الزمن المطلوب $= \\frac{٤٠٠}{٨٠} = ٥$ ساعات.",
                ("أ", "$٤$ ساعات"), ("ب", "$٥$ ساعات"), ("ج", "$٦$ ساعات"), ("د", "$٤.٥$ ساعات")),

            CreateQ("كمي", "إحصاء", 3, 0.1, "أسئلة الاختيار من متعدد",
                "المتوسط الحسابي يساوي مجموع القيم مقسوماً على عددها.",
                "المتوسط الحسابي لخمسة أعداد يساوي $١٤$. إذا أضفنا عدداً سادساً فأصبح المتوسط الجديد $١٦$، فما قيمة العدد السادس؟",
                null, "د",
                "مجموع الأعداد الخمسة $= ٥ \\times ١٤ = ٧٠$. مجموع الستة $= ٦ \\times ١٦ = ٩٦$. العدد السادس $= ٩٦ - ٧٠ = ٢٦$.",
                ("أ", "$١٨$"), ("ب", "$٢٠$"), ("ج", "$٢٤$"), ("د", "$٢٦$")),

            CreateQ("كمي", "المقارنة الكمية", 3, 0.4, "المقارنة الكمية",
                "قارن بين القيمة الأولى والقيمة الثانية ثم اختر الإجابة الصحيحة.",
                "قارن بين:\nالقيمة الأولى: $\\sqrt{٥٠} + \\sqrt{١٨}$\nالقيمة الثانية: $\\sqrt{١٢٨}$",
                null, "ج",
                "القيمة الأولى $= ٥\\sqrt{٢} + ٣\\sqrt{٢} = ٨\\sqrt{٢}$. القيمة الثانية $= ٨\\sqrt{٢}$. إذن القيمتان متساويتان.",
                ("أ", "القيمة الأولى أكبر"), ("ب", "القيمة الثانية أكبر"), ("ج", "القيمتان متساويتان"), ("د", "المعطيات غير كافية")),

            CreateQ("كمي", "المقارنة الكمية", 4, 0.9, "المقارنة الكمية",
                "قارن بين القيمة الأولى والقيمة الثانية، علماً بأن $س$ عدد حقيقي غير صفري.",
                "إذا كان $س \\neq ٠$، فقارن بين:\nالقيمة الأولى: $س^٢$\nالقيمة الثانية: $س^٣$",
                null, "د",
                "عند $س = ٢$ تكون القيمة الثانية أكبر، وعند $س = -٢$ تكون القيمة الأولى أكبر؛ لذا المعطيات غير كافية.",
                ("أ", "القيمة الأولى أكبر"), ("ب", "القيمة الثانية أكبر"), ("ج", "القيمتان متساويتان"), ("د", "المعطيات غير كافية")),

            CreateQ("كمي", "المقارنة الكمية", 5, 1.3, "المقارنة الكمية",
                "قارن بين القيمتين دون استخدام آلة حاسبة.",
                "قارن بين:\nالقيمة الأولى: $٣^{٤٤}$\nالقيمة الثانية: $٢^{٥٥}$",
                null, "أ",
                "بقسمة الأسين على $١١$: تصبح القيمة الأولى $٣^٤ = ٨١$ والقيمة الثانية $٢^٥ = ٣٢$، إذن القيمة الأولى أكبر.",
                ("أ", "القيمة الأولى أكبر"), ("ب", "القيمة الثانية أكبر"), ("ج", "القيمتان متساويتان"), ("د", "المعطيات غير كافية"))
        };

        // 4. Verbal Questions
        var verbalQuestions = new List<Question>
        {
            CreateQ("لفظي", "استيعاب المقروء", 2, -0.3, "استيعاب المقروء",
                "اقرأ النص في الجهة اليسرى بالكامل ثم أجب عن السؤال التالي.",
                "وفقاً للنص، ما السبب الرئيسي الذي دفع الخطاطين إلى ابتكار خطوط أكثر ليونة بعد الخط الكوفي؟",
                null, "ب",
                "ورد في الفقرة الثانية أن الحاجة إلى السرعة في التدوين الإداري والعلمي دفعت إلى ابتكار خطوط أكثر مرونة.",
                ("أ", "ندرة الأحبار المناسبة للكتابة على الورق"),
                ("ب", "الحاجة إلى السرعة في التدوين الإداري والعلمي"),
                ("ج", "صعوبة نقش الخط الكوفي على جدران المساجد"),
                ("د", "تراجع الاهتمام بكتابة المصاحف الشريفة"),
                readingStimulus.Id),

            CreateQ("لفظي", "استيعاب المقروء", 3, 0.2, "استيعاب المقروء",
                "عد إلى الفقرة الثالثة من النص وحدد الإجابة الدقيقة.",
                "ما وحدة القياس التي اعتمدها ابن مقلة لضبط نسب الحروف في «الخط المنسوب»؟",
                null, "أ",
                "أوضح النص في الفقرة الثالثة أن ابن مقلة جعل النقطة المعينة برأس القلم وحدة قياس دقيقة لضبط الحروف.",
                ("أ", "النقطة المعينة برأس القلم"),
                ("ب", "طول السطر الكامل في الصفحة"),
                ("ج", "عرض المسافة بين كل كلمتين"),
                ("د", "مساحة النقوش المعمارية"),
                readingStimulus.Id),

            CreateQ("لفظي", "استيعاب المقروء", 3, 0.3, "استيعاب المقروء",
                "استنبط الإجابة الصحيحة مما ورد في الفقرة الرابعة من النص.",
                "يدل امتداد الخط العربي إلى المسكوكات والعمارة والمنسوجات على أنه:",
                null, "ج",
                "يشير النص إلى أن الخط العربي أصبح لغة بصرية موحدة تعكس الهوية الثقافية للأمة.",
                ("أ", "اقتصر استخدامه على الكتب التاريخية فقط"),
                ("ب", "فقد قيمته الفنية خارج المصاحف"),
                ("ج", "تحول إلى لغة بصرية موحدة تعكس الهوية الثقافية"),
                ("د", "توقف تطوره بانتهاء العصر العباسي"),
                readingStimulus.Id),

            CreateQ("لفظي", "استيعاب المقروء", 4, 0.7, "استيعاب المقروء",
                "اختر العنوان الأنسب لمجمل أفكار النص.",
                "ما الفكرة الرئيسية التي تخلص إليها الفقرة الأخيرة من النص؟",
                null, "د",
                "تركز الفقرة الأخيرة على استعادة الخط العربي حضوره في التصميم الرقمي بالمواءمة بين الأصالة ومتطلبات الشاشات الحديثة.",
                ("أ", "استبدال الحروف الرقمية بالقلم التقليدي تماماً"),
                ("ب", "اندثار قواعد الخط الكوفي والنسخ في العصر الحديث"),
                ("ج", "اقتصار الخط العربي على المتاحف التاريخية"),
                ("د", "استمرار حضور الخط العربي عبر المواءمة بين الأصالة والتصميم الرقمي"),
                readingStimulus.Id),

            CreateQ("لفظي", "التناظر اللفظي", 1, -0.8, "التناظر اللفظي",
                "في بداية السؤال كلمتان ترتبطان بعلاقة معينة، اختر من البدائل ما يماثل هذه العلاقة وبنفس الترتيب.",
                "طبيب : سماعة",
                null, "أ",
                "العلاقة (صاحب المهنة : أداته)، والنجار أداته المنشار بنفس الترتيب.",
                ("أ", "نجار : منشار"), ("ب", "قلم : كاتب"), ("ج", "مدرسة : معلم"), ("د", "سفينة : بحر")),

            CreateQ("لفظي", "التناظر اللفظي", 2, -0.2, "التناظر اللفظي",
                "حدد العلاقة الدقيقة بين الكلمتين في رأس السؤال.",
                "غمد : سيف",
                null, "ج",
                "العلاقة (احتواء / مكان حفظ): الغمد يحفظ السيف، والجراب يحفظ السكين.",
                ("أ", "قمر : ليل"), ("ب", "كتاب : قراءة"), ("ج", "جراب : سكين"), ("د", "رمح : فارس")),

            CreateQ("لفظي", "التناظر اللفظي", 4, 0.8, "التناظر اللفظي",
                "انتبه إلى التدرج والاتجاه بين طرفي العلاقة.",
                "ابتسامة : ضحك",
                null, "ب",
                "العلاقة (تدرج من الأقل إلى الأعلى): الابتسامة تتصاعد إلى ضحك، والنسيم يتصاعد إلى عاصفة.",
                ("أ", "عاصفة : ريح"), ("ب", "نسيم : عاصفة"), ("ج", "نوم : يقظة"), ("د", "جوع : شبع")),

            CreateQ("لفظي", "إكمال الجمل", 2, -0.1, "إكمال الجمل",
                "اختر الزوج المناسب لملء الفراغين بحيث يستقيم المعنى.",
                "القراءة ......... العقل، وتوسع ......... الإنسان في فهم الحياة.",
                null, "أ",
                "تغذّي العقل وتوسّع مدارك الإنسان هو السياق اللغوي الأدق والأصح.",
                ("أ", "تغذي - مدارك"), ("ب", "تضعف - خطوات"), ("ج", "تغلق - معارف"), ("د", "تشتت - أهداف")),

            CreateQ("لفظي", "الخطأ السياقي", 3, 0.4, "الخطأ السياقي",
                "في الجملة التالية أربع كلمات مميزة بين قوسين، حدد الكلمة التي لا تتفق مع المعنى العام للجملة.",
                "من [أجمل] صفات القائد الناجح أن [يستشير] أصحاب الخبرة، وأن [يتسرع] في اتخاذ قراراته [المصيرية].",
                null, "ج",
                "الكلمة المخالفة للسياق هي (يتسرع)، والصواب أن (يتأنى).",
                ("أ", "أجمل"), ("ب", "يستشير"), ("ج", "يتسرع"), ("د", "المصيرية")),

            CreateQ("لفظي", "الخطأ السياقي", 5, 1.2, "الخطأ السياقي",
                "حدد الكلمة التي يفسد وجودها المعنى السليم للجملة.",
                "إن [الإسراف] في استخدام الموارد الطبيعية يؤدي إلى [استدامتها] للأجيال القادمة، مما يتطلب [وعياً] مجتمعياً [راسخاً].",
                null, "ب",
                "الإسراف يؤدي إلى (استنزافها) وليس (استدامتها).",
                ("أ", "الإسراف"), ("ب", "استدامتها"), ("ج", "وعياً"), ("د", "راسخاً"))
        };

        // 5. Listening Questions
        var listeningQuestions = new List<Question>
        {
            CreateQ("استماع", "فهم المسموع", 2, 0.0, "قسم الاستماع",
                "استمع إلى المقطع الصوتي في الجهة اليسرى بتركيز. لا يمكن إيقاف المقطع أو إعادته بعد بدء التشغيل.",
                "بعد الاستماع إلى المقطع التجريبي، ما القاعدة التنظيمية المطبقة على تشغيل المقاطع الصوتية في اختبارات قياس المحوسبة؟",
                null, "أ",
                "يُشغَّل المقطع الصوتي مرة واحدة فقط تلقائياً بعد عداد القراءة المسبقة دون إيقاف أو إعادة.",
                ("أ", "يُشغَّل المقطع مرة واحدة فقط دون إيقاف أو إعادة"),
                ("ب", "يمكن إعادة المقطع ثلاث مرات متتالية"),
                ("ج", "يتاح شريط تقديم وترجيع تفاعلي للمختبر"),
                ("د", "يمكن الانتقال إلى شاشة المراجعة لإعادة الاستماع"),
                listeningStimulus.Id),

            CreateQ("استماع", "فهم المسموع", 2, 0.1, "قسم الاستماع",
                "أجب عن السؤال الثاني المرتبط بنفس المقطع الصوتي.",
                "ماذا يحدث عند الضغط على زر «التالي» في السؤال الأخير من قسم الاستماع؟",
                null, "ج",
                "تتجاوز أقسام الاستماع شاشة المراجعة وتُغلق مباشرة عند إتمام السؤال الأخير أو انتهاء الوقت.",
                ("أ", "يُعاد تشغيل المقطع الصوتي تلقائياً"),
                ("ب", "تفتح نافذة المعادلات الهندسية"),
                ("ج", "يُغلق قسم الاستماع مباشرة دون المرور بشاشة المراجعة"),
                ("د", "يُرحَّل الوقت المتبقي إلى القسم التالي"),
                listeningStimulus.Id)
        };

        foreach (var q in quantQuestions.Concat(verbalQuestions).Concat(listeningQuestions))
            await _questionRepo.SaveQuestionAsync(q, ct);

        // 6. Clean, Concise Blueprints matching the minimalist selector
        var quickSim = new ExamBlueprint
        {
            Name = "اختبار تجريبي سريع (قدرات)",
            Description = "",
            TutorialMinutes = 10,
            SurveyMinutes = 5,
            IsAdaptiveMst = true,
            Sections =
            [
                new BlueprintSection { SectionOrder = 1, Title = "القسم الأول: كمي", SectionType = SectionType.Quantitative, DurationMinutes = 8, QuestionCount = 6, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\"]}" },
                new BlueprintSection { SectionOrder = 2, Title = "القسم الثاني: لفظي", SectionType = SectionType.Verbal, DurationMinutes = 8, QuestionCount = 6, AllowFormulas = false, AllowReview = true, DomainFilterJson = "{\"domains\":[\"لفظي\"],\"includeStimulusGroups\":true}" },
                new BlueprintSection { SectionOrder = 3, Title = "القسم الثالث: كمي", SectionType = SectionType.Quantitative, DurationMinutes = 7, QuestionCount = 5, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\"]}" },
                new BlueprintSection { SectionOrder = 4, Title = "القسم الرابع: الاستماع", SectionType = SectionType.Listening, DurationMinutes = 3, QuestionCount = 2, AllowFormulas = false, AllowReview = false, DomainFilterJson = "{\"domains\":[\"استماع\"],\"includeStimulusGroups\":true}" }
            ]
        };

        var fullQudrat = new ExamBlueprint
        {
            Name = "محاكاة اختبار القدرات الكامل",
            Description = "",
            TutorialMinutes = 10,
            SurveyMinutes = 5,
            IsAdaptiveMst = true,
            Sections =
            [
                new BlueprintSection { SectionOrder = 1, Title = "القسم الأول", SectionType = SectionType.Standard, DurationMinutes = 25, QuestionCount = 24, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\",\"لفظي\"]}" },
                new BlueprintSection { SectionOrder = 2, Title = "القسم الثاني", SectionType = SectionType.Quantitative, DurationMinutes = 25, QuestionCount = 24, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\"]}" },
                new BlueprintSection { SectionOrder = 3, Title = "القسم الثالث", SectionType = SectionType.Verbal, DurationMinutes = 25, QuestionCount = 24, AllowFormulas = false, AllowReview = true, DomainFilterJson = "{\"domains\":[\"لفظي\"]}" },
                new BlueprintSection { SectionOrder = 4, Title = "القسم الرابع", SectionType = SectionType.Quantitative, DurationMinutes = 25, QuestionCount = 24, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\"]}" },
                new BlueprintSection { SectionOrder = 5, Title = "القسم الخامس", SectionType = SectionType.Verbal, DurationMinutes = 25, QuestionCount = 24, AllowFormulas = false, AllowReview = true, DomainFilterJson = "{\"domains\":[\"لفظي\"]}" }
            ]
        };

        var customPractice = new ExamBlueprint
        {
            Name = "قسم تدريبي مخصص",
            Description = "",
            TutorialMinutes = 10,
            SurveyMinutes = 5,
            IsAdaptiveMst = false,
            Sections =
            [
                new BlueprintSection { SectionOrder = 1, Title = "القسم التدريبي", SectionType = SectionType.Standard, DurationMinutes = 15, QuestionCount = 10, AllowFormulas = true, AllowReview = true, DomainFilterJson = "{\"domains\":[\"كمي\",\"لفظي\"],\"includeStimulusGroups\":true}" }
            ]
        };

        await _blueprintRepo.SaveBlueprintAsync(quickSim, ct);
        await _blueprintRepo.SaveBlueprintAsync(fullQudrat, ct);
        await _blueprintRepo.SaveBlueprintAsync(customPractice, ct);
    }

    private static Question CreateQ(
        string domain,
        string subSkill,
        int tier,
        double irtB,
        string instructionHeader,
        string instructionText,
        string stemText,
        string? diagramPath,
        string correctLabel,
        string explanation,
        (string Label, string Text) optA,
        (string Label, string Text) optB,
        (string Label, string Text) optC,
        (string Label, string Text) optD,
        long? stimulusId = null)
    {
        return new Question
        {
            StimulusId = stimulusId,
            Domain = domain,
            SubSkill = subSkill,
            DifficultyTier = tier,
            IrtDifficultyB = irtB,
            InstructionHeader = instructionHeader,
            InstructionText = instructionText,
            StemText = stemText,
            DiagramPath = diagramPath,
            CorrectOptionLabel = correctLabel,
            ExplanationText = explanation,
            SourcePdfName = "بنك قياس",
            CreatedAt = DateTime.UtcNow,
            Options =
            [
                new QuestionOption { Label = optA.Label, OptionOrder = 1, OptionText = optA.Text },
                new QuestionOption { Label = optB.Label, OptionOrder = 2, OptionText = optB.Text },
                new QuestionOption { Label = optC.Label, OptionOrder = 3, OptionText = optC.Text },
                new QuestionOption { Label = optD.Label, OptionOrder = 4, OptionText = optD.Text }
            ]
        };
    }
}
