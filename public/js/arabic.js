// Translate interface labels only. Keep catalogue and member text intact.
const labels = new Map(
  `Home|الرئيسية
Browse|تصفح
Schedule|الجدول
My List|قائمتي
Random|عشوائي
Search|بحث
Search anime|ابحث عن أنمي
Search movies and TV|ابحث عن فيلم أو مسلسل
Settings|الإعدادات
Account|الحساب
Community|المجتمع
Stats|الإحصائيات
Requests|الطلبات
History|السجل
View all|عرض الكل
See all|عرض الكل
Continue watching|متابعة المشاهدة
Trending|الرائج
Top 10|أفضل ١٠
Top 10 today|أفضل ١٠ اليوم
Top 10 this season|أفضل ١٠ هذا الموسم
On TV this week|على التلفزيون هذا الأسبوع
In cinemas now|في السينما الآن
Coming to cinemas|قريبًا في السينما
Complete series|مسلسلات مكتملة
Trending this week|الرائج هذا الأسبوع
Top rated|الأعلى تقييمًا
Airing now|يعرض الآن
New this season|جديد هذا الموسم
Coming soon|قريبًا
Just completed|اكتمل مؤخرًا
Most popular|الأكثر شعبية
Fan favourites|مفضلات الجمهور
See all ›|عرض الكل ‹
Popular|الأكثر شعبية
Favorites|المفضلة
Upcoming|قريبًا
Completed|مكتمل
Airing|يعرض الآن
This season|هذا الموسم
Hidden gems|جواهر مخفية
Because you watched|لأنك شاهدت
From people you follow|من الأشخاص الذين تتابعهم
Popular here|الرائج هنا
Tonight|الليلة
More|المزيد
Back|رجوع
Close|إغلاق
Play|تشغيل
Watch now|شاهد الآن
Watch party|مشاهدة جماعية
Wide player|توسيع المشغل
Picture in picture|صورة داخل صورة
Mark watched|تحديد كمشاهَد
Auto next|تشغيل التالي تلقائيًا
Episodes|الحلقات
Season|الموسم
Cast|طاقم التمثيل
Genres|الأنواع
All|الكل
Movies|الأفلام
TV shows|المسلسلات
Watching|أشاهد حاليًا
Plan to watch|للمشاهدة لاحقًا
Watch queue|طابور المشاهدة
+ Watch queue|+ طابور المشاهدة
✓ In queue|✓ في الطابور
Remove|إزالة
Move up|نقل لأعلى
Move down|نقل لأسفل
Recently viewed across devices|عناوين شاهدتها مؤخرًا على أجهزتك
Viewing preferences|تفضيلات المشاهدة
Interface language|لغة الواجهة
Hide episode titles and descriptions|إخفاء عناوين الحلقات والأوصاف
Sync recently viewed titles for this profile|مزامنة آخر العناوين لهذا الملف
Stores the last ten title IDs on your account. Turning this off clears the synced copy.|يحفظ معرّفات آخر عشرة عناوين في حسابك. إيقاف المزامنة يمسح النسخة المحفوظة.
Homepage shelves|صفوف الصفحة الرئيسية
Report catalogue issue|الإبلاغ عن مشكلة في الفهرس
Report|إبلاغ
Save|حفظ
Cancel|إلغاء
Retry|إعادة المحاولة
Sign in|تسجيل الدخول
Sign out|تسجيل الخروج
Appearance|المظهر
Playback|التشغيل
TV mode|وضع التلفزيون`
    .split('\n')
    .map((x) => {
      const [k, v] = x.split('|');
      return [k.toLowerCase(), v];
    }),
);
export function install() {
  document.documentElement.lang = 'ar';
  document.documentElement.dir = 'rtl';
  const translate = (s) => labels.get(s.trim().toLowerCase());
  function visit(node) {
    if (node.nodeType === 3) {
      const el = node.parentElement;
      if (
        !el?.closest('button,label,summary,h2,h3,nav,header,.btn,.chip,.dock,a[href^="/"],footer') ||
        el.closest(
          '.card,.guide-line,.desc,.party-log,.club-post,.hero-title,#dash,[dir=auto],textarea,[contenteditable]',
        )
      )
        return;
      const value = translate(node.data);
      if (value) node.data = node.data.replace(node.data.trim(), value);
    } else if (node.nodeType === 1) {
      for (const attr of ['placeholder', 'aria-label', 'title']) {
        const val = node.getAttribute(attr);
        if (val && translate(val)) node.setAttribute(attr, translate(val));
      }
    }
  }
  function scan(node) {
    visit(node);
    if (node.nodeType !== 1) return;
    const w = document.createTreeWalker(node, 5);
    while (w.nextNode()) visit(w.currentNode);
  }
  scan(document.body);
  new MutationObserver((records) => {
    for (const r of records)
      if (r.type === 'characterData') visit(r.target);
      else r.addedNodes.forEach(scan);
  }).observe(document.body, { childList: true, subtree: true, characterData: true });
}
