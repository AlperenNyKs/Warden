# 🛡️ Warden — Hızlı Başlangıç & Kullanım Kılavuzu

## 📦 1. Kurulum

1. GitHub'da **Releases** sayfasından en son **`Warden-Setup-x.y.z.exe`** dosyasını indir.
2. Çalıştır. Windows "Bilgisayarınız korundu" (SmartScreen) derse: **Ek bilgi → Yine de çalıştır**
   (setup imzasız olduğu için bu uyarı normal).
3. Kurulumda **"PawnIO sürücüsünü kur"** seçili kalsın (CPU sıcaklık/saat/güç sensörleri için gerekli).
4. Bitince Warden tepside açılır. Açılışta başlasın istiyorsan **Ayarlar → Windows ile başlat**.

- **Güncelleme:** Warden açılışta ve 6 saatte bir yeni sürüm var mı bakar; varsa bildirim gelir, tıklayınca indirip kurar ve kendini yeniden açar (Ayarlar → Güncellemeler'den elle de kontrol edebilirsin). İndirilen setup GitHub'daki SHA256 özetiyle doğrulanmadan çalıştırılmaz. Ayarların korunur.
- **Kaldırma:** Ayarlar → Uygulamalar → Warden → Kaldır (açılış görevi de silinir).

## 📂 2. Dosya Konumları

- **Uygulama:** `C:\Program Files\Warden\Warden.exe`
- **Ayar ve Log Klasörü (AppData):** `%AppData%\Warden\`
  *(`Win + R` → `%AppData%\Warden`)*
  - `config.json` → Tüm kural, gecikme, telemetri favorileri ve ayarlar
  - `logs\service.log` → Arka plan çalışma kayıtları (otomatik 1 MB rotasyonlu)
  - `logs\telemetry.log` → Donanım sensörleri ve telemetri logları
  - `logs\crash.log` → Olası hata kayıtları

> ⚠️ **"Windows ile başlat" yalnızca korumalı klasörde çalışır.** Warden oturum açılışında yönetici yetkisiyle
> başlatılır. `C:\Projeler\Warden\bin\...` gibi standart kullanıcının yazabildiği bir klasörden çalışırsa, herhangi bir
> program `Warden.exe`'yi veya bir DLL'ini değiştirip yönetici yetkisi kazanabilir; bu yüzden Warden orada
> başlangıç görevi oluşturmaz. Setup ile Program Files'a kurmak bu sorunu çözer.

### Geliştirici: kaynaktan çalıştırma
```powershell
cd C:\Projeler\Warden
dotnet run -c Release
```

---

## 🎮 3. Özellikler ve Kullanım

1. **Arayüzü Açma:**
   - Ekranın sağ altındaki bildirim alanında (saatin yanında) **Warden kalkan ikonuna** tıklayın.

2. **Panel ve menü:**
   - Üstte açık olan oyun, oturum süresi ve uygulanan profiller; altında CPU / GPU göstergeleri (kırmızı çizgi sıcaklık sınırıdır), son 60 saniyenin sıcaklıkları ve kısa değerler. Buradan oyun taraması ve CSV kaydı başlatılabilir.
   - İlgili sayfalar sol menüde birlikte durur ve üstte sekme olarak açılır: **Oyunlar** (Oyunlar, Geçmiş), **Performans** (Sensörler, GPU, Benchmark), **Ayarlar** (Ayarlar, Durum).
   - Sol alttaki satırlar Sonar, Afterburner ve sıcaklık alarmının gerçek durumudur; tıklayınca Durum sayfası açılır.

3. **Oyunları Ayarlama (Oyunlar sayfası):**
   - Warden açıldıktan yaklaşık 30 saniye sonra yüklü oyunları kendisi tarar. Yeni veya kaldırılmış oyun varsa bildirim gösterir; bildirime tıklayınca bu sayfa açılır. Ayarlar → Sonar profil geçişi kartından kapatılabilir.
   - İstediğiniz an **"Yüklü Oyunları Tara"** butonuyla elle de tarayabilirsiniz.
   - SteelSeries GG'de oyuna özel bir profili olan oyunlara (ör. "Valorant Pro Preset", "War Thunder") o profil otomatik atanır. Var olan kurallarınız değiştirilmez; otomatik atanan bir kuralı silerseniz tekrar atanmaz.
   - Bilgisayardan kaldırılan oyunlar bir sonraki taramada listeden ve kurallardan silinir. Elle eklediğiniz oyunlara dokunulmaz.
   - Diğer oyunlar için karşısındaki menüden SteelSeries Sonar profilini eşleştirin.
   - **"Oyun ayarları"** düğmesiyle oyuna özel Afterburner profili ve CPU / GPU sıcaklık sınırı verin. Boş alan genel ayarı kullanır. GPU profili oyun açılınca uygulanır, kapanınca GPU sayfasındaki varsayılan profil yeniden uygulanır. Oyuna verilen sınır, sıcaklık alarmı kapalı olsa bile uyarır.

4. **Sistem Telemetrisi (Sensörler):**
   - CPU ve GPU sıcaklıkları, saat hızları, watt tüketimleri ve kullanım oranlarını canlı izleyin.
   - İstediğiniz metriğin yanındaki `★` butonuna basarak üstteki Hızlı Bakış alanına sabitleyin.
   - `📈` butonuna basarak 60 saniyelik canlı grafiğe dahil edin.
   - **Kayıt:** "⏺ Kaydı başlat" ile o anki değerleri CSV dosyasına yazar (Excel ile açılır). "Kuralı olan bir oyun açıkken otomatik kaydet" seçiliyse oyun açılınca başlar, kapanınca durur. Dosyalar: `%AppData%\Warden\sessions`.
   - **Sıcaklık alarmı (Bildirimler):** CPU veya GPU sıcaklığı 10 saniye boyunca sınırın (varsayılan CPU 90°C, GPU 85°C) üstünde kalırsa bildirim gelir.
   - **Oturum özeti (Bildirimler):** Kuralı olan bir oyun kapanınca oynama süresi ve oyun boyunca görülen en yüksek CPU/GPU sıcaklığı bildirim olarak gösterilir (ör. "War Thunder · 1 sa 42 dk / CPU en yüksek 88 °C · GPU en yüksek 79 °C"). 1 dakikadan kısa oturumlar gösterilmez.

5. **GPU Monitör & Afterburner (GPU):**
   - NVIDIA, AMD ve Intel ekran kartlarını destekler. GPU saat hızı belirlenen sınırı aştığında hedef MSI Afterburner profilini otomatik uygular (Afterburner farklı bir klasöre kuruluysa da bulunur).

6. **Aygıt Yöneticisi (Ses):**
   - İstemediğiniz sanal veya hayalet ses aygıtlarını arka planda otomatik devre dışı bırakır.

7. **Oyun Geçmişi (Geçmiş):**
   - Kuralı olan bir oyun kapanınca oturum kaydedilir (1 dakikadan kısa olanlar hariç): oyun başına toplam süre, oturum sayısı, son oynama tarihi ve ortalama / en yüksek CPU-GPU sıcaklığı; altında son 25 oturum.
   - Sıcaklıklar için donanım izleme açık olmalıdır; oyun açıkken sensörler çalışmaya devam eder. Oyunun ilk dakikası (yükleme ekranı, menü) sıcaklık ortalamasına ve en yüksek değere sayılmaz; oynama süresi yine baştan sayılır. Kayıtlar `%AppData%\Warden\history.json` dosyasındadır (en fazla 1000 oturum).
   - **Disk alanı:** Kurulu oyunlar boyutlarıyla, en büyük önce listelenir. 60 gündür oynanmayan veya Steam'de hiç açılmamış oyunlar renkli gösterilir; böylece yer açmak için neyin silinebileceği görülür. Son oynama Steam oyunlarında Steam'in kendi kaydından, diğer mağazalarda Warden geçmişinden gelir (kayıt yoksa "Bilinmiyor"). Altta oyun sürücülerinin boş alanı yazar.
   - Oyunların kurulu olduğu bir sürücüde boş alan %10'un altına düşerse açılış taramasından sonra bildirim gelir (günde en fazla bir kez).

8. **Benchmark (Ayarlar → Modüller → Benchmark / Karşılaştırma; varsayılan kapalı):**
   - Ayarları (ör. Afterburner profili) siz değiştirirsiniz, Warden ölçer. Kaydı Benchmark sayfasındaki butonla ya da oyunun içinden **Ctrl+Shift+F10** ile başlatıp durdurun (tuş Ayarlar'dan F9–F12 seçilebilir). Kayda etiket verebilirsiniz; boşsa "Kayıt N" olur, sonradan listede tıklayıp değiştirilebilir.
   - Saniyede bir kaydedilir: FPS ve kare süresi (RTSS'ten — MSI Afterburner ile gelir, açık olmalı), CPU/GPU sıcaklığı, watt, frekans ve yük.
   - Özet: ilk 10 sn (ayarlanabilir) ısınma olarak atılır; ortalama FPS (kare sayısı ÷ süre), %1 low (kare sürelerinin 99. yüzdeliği), ortalama ve p95 sıcaklık, ortalama watt, MHz (ortalama, en düşük ve en yüksek; CPU için o anki en hızlı çekirdek) ve watt başına FPS (GPU / CPU / Toplam seçilebilir). RTSS kare kare veri veremezse %1 low saniyelik FPS'ten yaklaşık hesaplanır ve "≈" ile gösterilir.
   - Kayıtlar `%AppData%\Warden\benchmarks` klasöründedir. Adil karşılaştırma için aynı sahneyi en az 3–5 dakika test edin.
   - **Karşılaştırma:** Listedeki kayıtları işaretleyin (en az iki farklı etiket, en fazla 4). Aynı etiketli kayıtların ortalaması alınır. Temel, bir sütundaki **"Temel yap"** ile seçilir; sütunların sırası başlıkları sürükleyip bırakarak değiştirilir (grubun rengi sırayla değişmez). Tablonun üstünde her grup için tek satırlık özet (FPS, %1 low, kararlı GPU sıcaklığı, GPU gücü) yer alır. Farklar sıcaklıkta °C, diğerlerinde % olarak verilir; yeşil iyileşme, kırmızı kötüleşme, MHz ve yük yalnızca bilgi amaçlıdır. **Kararlı sıcaklık** kaydın son 60 saniyesinin ortalamasıdır (ısınmış sistemin oturduğu değer). Her grupta 2+ kayıt varsa, kayıtlar arası dalgalanmadan küçük farklar gri ve "~" ile gösterilir; tek kayıtta bu hesaplanamaz, bu yüzden her ayarla 2–3 kayıt alın. Kayıt süreleri çok farklıysa uyarı çıkar. Altta FPS ve seçilen ölçü (varsayılan GPU sıcaklığı) iki ayrı grafikte zamana göre çizilir; fareyle üzerine gelince o saniyedeki değerler görünür.
   - **Turlar:** Uzun tek bir kayıt, GPU yükünün en az 3 saniye %50'nin altına düştüğü yerlerden (menü, yükleme) otomatik olarak turlara bölünür; 20 saniyeden kısa parçalar tur sayılmaz. Her tur karşılaştırmada ayrı bir satırdır ve aynı etiketli turlar gruplanır. Her tura gözlenen GPU frekansı ve watt'tan etiket önerilir ("1575 MHz sabit", "Güç sınırında · 143 W"); etiket listede tıklanıp değiştirilebilir. Etiket kutusunu boş bırakırsanız kaydın kendisine de bu öneri verilir. Otomatik bölme yanlışsa **"Turları düzenle"** ile zaman çizelgesinde elle bölün: grafiğe tıklamak keser, kesim çizgisi sürüklenir, sağ tık siler; üst şeride tıklamak o bölümü dahil eder ya da dışarıda bırakır.
   - **CSV dışa aktar:** Karşılaştırma tablosunu ve seçilen kayıtların saniyelik verilerini iki CSV dosyası olarak kaydeder (Excel'de doğrudan açılır).

   - **Nasıl test yapılır?** (sayfada da var):
     1. Her turu aynı sahnede yapın: oyunun hazır benchmark aracı (ör. Black Myth: Wukong Benchmark Tool) ya da hep aynı rota.
     2. Önce bir ısınma turu yapın ve onu karşılaştırmaya almayın: ilk turda shader'lar derlenir, sistem henüz soğuktur.
     3. Fabrika ayarını hem başta hem sonda test edin (fabrika → A → B → fabrika): oda ya da sistem test boyunca ısındıysa iki fabrika turu bunu gösterir.
     4. Profili oyun menüdeyken değiştirin: tek uzun kayıtta menü turlar arasındaki ara olur, profil değişikliği hiçbir turun içine düşmez.
     5. Ayarları dönüşümlü sıralayın (A → B → A → B), aynı ayarı arka arkaya yapmayın: yavaş ısınma tek bir ayarın üstüne binmez; aynı etiketli turlar gruplanır ve farkın gerçek olup olmadığı hesaplanır.
     6. Her turu en az 3–5 dakika tutun: dizüstünde sıcaklık ancak birkaç dakikada oturur.

9. **Sistem Durumu (Durum):**
   - İlk açılışta otomatik gelir. SteelSeries GG / Sonar, MSI Afterburner, PawnIO, ekran kartı ve kurulum konumunu kontrol eder; eksik olan için "İndir" butonu gösterir. Kapalı modüllerin bağımlılıkları "Modül kapalı" olarak gösterilir.

10. **Modüller (Ayarlar → Modüller):**
   - Kullanmadığınız özellikleri kapatabilirsiniz: **Sonar profil geçişi**, **Ses cihazı denetleyicisi**, **Donanım izleme** (sensörler, sıcaklık alarmı, CSV kaydı) ve **GPU / Afterburner profili**.
   - Kapalı modül arka planda hiç çalışmaz: Sonar kapalıyken GG'ye bağlanılmaz, donanım izleme kapalıyken sensör sürücüsü yüklenmez. Sayfası menüde soluk görünür; açmak için sayfadaki **"Modülü aç"** butonunu kullanabilirsiniz.
   - Sonar kapalıyken de oyun takibi sürer: Panel'deki aktif oyun ve oyun açılınca otomatik CSV kaydı çalışmaya devam eder.
   - GPU profili saat hızını sensörlerden okuduğu için donanım izleme açık olmalıdır.
   - Her modülün kendi ayarları kendi kartındadır (ör. oyun kontrol sıklığı ve oyun taraması Sonar kartında); modül kapalıyken bu ayarlar gizlenir. Ayarlar anında kaydedilir, ayrı bir "Kaydet" butonu yoktur.
   - **Bildirimler sayfası:** her bildirimi ayrı ayrı açıp kapatabilir, önemini seçebilirsiniz. Oyundayken yalnızca "Önemli" olanlar gösterilir, kalanlar oyun bitince tek kartta gelir. Sıcaklık alarmı, sınırları ve oturum özeti de buradadır.

11. **Kulaklık / fare pili (Ayarlar → Özellikler → Kulaklık / fare pili; varsayılan açık):**
   - Her kablosuz cihaz için tepside ayrı bir ikon açılır: kulaklık ya da fare simgesi pil seviyesine göre alttan dolar; üzerine gelince cihaz adı ve tam yüzde görünür. Değer dakikada bir doğrudan USB dongle'dan okunur, NGENUITY ya da ATK yazılımı gerekmez.
   - Desteklenen: **HyperX Cloud III S Wireless** ve **ATK fareler** (dongle ya da kabloyla).
   - Ayarlanabilir: kulaklığı / fareyi ayrı ayrı gösterme, düşük ve kritik eşikler (varsayılan %40 / %20) ve normal, düşük, kritik, şarj renkleri ("Sıfırla" varsayılanlara döndürür).
   - Gri = kapalı ya da uykuda (son bilinen değer). Dongle çıkarılınca ikon kaybolur.
   - HyperX dongle'ının bilinen bir yazılım hatası var: PC açılırken takılıysa, çıkarılıp yeniden takılana kadar pil bilgisini iletmeyebilir (ses çalışmaya devam eder). Bunu yazılımla düzeltmek mümkün değil; Warden durumu algılar ve dongle'ı çıkarıp takmanız için bildirim gösterir.
   - Fare uykudayken dongle pil sorusuna yanıt vermez; fareyi oynatınca bir dakika içinde güncellenir.

12. **Ağ kullanımı (Ayarlar → Modüller → Ağ kullanımı; varsayılan kapalı):**
   - Şu an hangi uygulama ve hizmetin ne kadar indirme / yükleme yaptığını saniyede bir gösterir. `svchost.exe` tek satır değildir, içindeki asıl hizmetin adıyla (ör. Windows Update) ayrılır.
   - Ölçüm Windows çekirdeğinin ağ olaylarından (ETW) bayt bayt yapılır; tahmin ya da örnekleme yoktur, sonuç her saniyenin bitiminden yaklaşık 0,15 sn sonra gelir. Sürücü yüklenmez, trafiğin içeriği okunmaz.
   - **Grafik:** Son 5 dakikanın hızı ve pingi. Üzerine gelince o saniyede hattı kimin kullandığı yazar.
   - **Ping sıçramaları:** Pencere kapalıyken ve oyundayken de kaydedilir (son 50 olay, Warden kapanınca silinir). Nasıl okunur:
     - *Bu bilgisayarın trafiği* → adı yazan uygulamayı durdurun ya da hızını sınırlayın.
     - *Bilgisayar ile modem arası* → Wi-Fi sinyali, kablo veya modem.
     - *Neden bu bilgisayar gibi görünmüyor* → internet sağlayıcısı veya evdeki başka bir cihaz (telefon, TV, konsol). Bunlar buradan görülemez.
   - Neden satırı bir tahmindir: o anki trafik, ping iyiyken görülen trafikle karşılaştırılır.
   - İndirme / Yükleme kutuları ağ kartının sayacıdır ve paket başlıklarını da içerir; bu yüzden uygulamaların toplamından biraz yüksektir. Tüm trafiği taşıyan bir VPN açıkken aynı trafik hem uygulamada hem VPN hizmetinde görünebilir.
   - Açıkken modeme ve `1.1.1.1` adresine saniyede bir ping gönderilir. Arka planda işlemci yükü çok küçüktür (normal kullanımda bir çekirdeğin %2'sinden az); kapalıyken hiçbir şey çalışmaz.

13. **Kapatma:**
   - Sistem tepsisindeki kalkan ikonuna sağ tıklayıp **"Çıkış"** (İngilizcede "Exit") diyerek tamamen kapatabilirsiniz. Pencereyi çarpıdan (X) kapatmak uygulamayı kapatmaz, tepside sessizce korumaya devam eder.
