# ROG Strix Display

ASUS ROG Strix **XG27ACMES** başta olmak üzere **DDC/CI** destekli harici monitörler için geliştirilmiş hafif, hızlı ve sürücüsüz bir Windows (`.NET 8` / WPF) ekran kontrol uygulamasıdır.

**ASUS DisplayWidget Center** olmadan bağımsız çalışır; parlaklık, kontrast, renk sıcaklığı, doygunluk, keskinlik, gamma, ses ve giriş kaynağını doğrudan donanımdan (**MCCS / Win32 `dxva2.dll`**) kontrol eder.

> **Sürüm:** `v4.1.1` • **Platform:** Windows 10 / 11 (x64, `.NET 8 Desktop Runtime`)

---

## Özellikler

- **Doğrudan Donanım Kontrolü (DDC/CI):**
  - Parlaklık (`0x10`) ve Kontrast (`0x12`)
  - Renk Doygunluğu (`0x8A`), Keskinlik (`0x87`), RGB Gain (`0x16 / 0x18 / 0x1A`)
  - Gamma (`1.8 – 2.6`, `0x72`) ve Renk Sıcaklığı (`5000K – 9300K / Kullanıcı`, `0x14`)
  - Monitör Sesi (`0x62`), Sessize Alma (`0x8D`) ve Giriş Kaynağı Seçimi (`DP / HDMI / USB-C`, `0x60`)
  - Capabilities önbellekleme + tek yazıcı kuyruğu (hızlı kaydırmada I2C takılması olmaz)

- **Hibrit Otomatik Profiller (Gündüz / Gece / Oyun):**
  - Saat dilimlerine göre **Gündüz** / **Gece** otomatik geçişi
  - **Kişisel oyun listesi** + **Direct3D tam ekran algılama** + isteğe bağlı salt-okunur **DisplayWidget Center** oyun listesi (`150+` oyun)
  - Otomatik mod açıkken elle parlaklık değiştirilirse mod **kapanmaz**: **`GEÇİCİ`** rozetiyle bir sonraki saat dilimine veya oyun açılıp kapanana kadar senin ayarını korur; dilersen tek tıkla **Gündüz / Gece / Oyun** profiline kaydedebilirsin.

- **Uygulamaya Özel Parlaklık & Kontrast (`v4.0.0`):**
  - Oyun çalışmıyorken seçtiğin `.exe` uygulamaları (ör. `photoshop.exe`, `acad.exe`, `chrome.exe`) açıldığında otomatik özel parlaklık/kontrast profiline geçer.

- **Sadece Seçili Monitörü Karartma (Blackout) & Akıllı Medya Koruması (`v4.1.0`):**
  - Çift monitörde laptop ekranını açık bırakıp yalnızca seçili ASUS monitörü tam siyah perde + `%0` arka ışığa indirir (`Ctrl+Alt+K`).
  - Boşta kalınca otomatik karartma (`Kapalı / 5 / 10 / 15 / 30 dk`): fare/klavye hareket edince anında uyanır.
  - **Dizi / Video / Oyunda Engelle (`MediaGuardService`):** Netflix, Prime Video, Disney+, YouTube, BluTV, Exxen, VLC vb. medya oynatıcılar, tam ekran video/sunum, oyunlar veya hoparlör/kulaklıktan aktif ses çaldığı sürece (`30 sn` sessiz sahne tamponu ile) ekran **otomatik kararmaz**.

- **Yüzen Mini HUD & Temalı Sistem Tepsisi:**
  - Ekran kenarına göre otomatik açılış yönü değiştiren, sürüklenebilir, tekerlekle parlaklık ayarlanan küçük yüzen HUD.
  - Sistem tepsisi sağ-tık menüsü aktif temaya göre otomatik koyu/açık renklendirilir.
  - **7 Tema:** `ROG`, `TUF Gaming`, `Prime`, `ProArt`, `ROG 20th`, `Açık Mod` ve `Sistem`.

- **Hassas Kontrol:**
  - `← / →` (ve `↑ / ↓`) ile `±1%` ince parlaklık ayarı
  - Fare yan tuşlarıyla (`XButton1 / XButton2`) sayfalar arası ileri/geri geçiş
  - Tek örnek (single-instance) çalışma: simgeye tekrar tıklayınca mevcut pencere öne gelir.

---

## Global Kısayollar

| Kısayol | İşlev |
|---|---|
| `Ctrl + Alt + ↑` | Parlaklığı artır |
| `Ctrl + Alt + ↓` | Parlaklığı azalt |
| `Ctrl + Alt + 7` | Otomatik Mod |
| `Ctrl + Alt + 8` | Gündüz Profili |
| `Ctrl + Alt + 9` | Gece Profili |
| `Ctrl + Alt + 0` | Oyun Profili |
| `Ctrl + Alt + K` | Seçili Monitörü Karart / Aç |

---

## Kurulum & Çalıştırma

### Hazır Sürüm (Önerilen)
1. **Releases** bölümünden **`ROG-Strix-Display-v4.1.1-win-x64.zip`** dosyasını indir ve bir klasöre çıkart.
2. Sisteminde [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0) kurulu olduğundan emin ol.
3. **`ROG Parlaklık Kontrol.exe`** dosyasını çalıştır.
4. Monitör OSD menüsünde **DDC/CI** özelliğinin açık olduğundan emin ol.

> İlk çalıştırmada ayarlar uygulama klasöründe `config.json` olarak oluşturulur.

### Kaynak Koddan Derleme
```powershell
git clone https://github.com/mvk-labs/ROG-Strix-Display.git
cd ROG-Strix-Display
dotnet publish RogBrightness.csproj -c Release -r win-x64 --self-contained false -o ./publish
```

### Tanılama (Self-Test)
```powershell
"ROG Parlaklık Kontrol.exe" --self-test
```

---

## Sorumluluk & Marka Notu

- Bu proje **resmî bir ASUS uygulaması değildir**; kişisel kullanım için geliştirilmiş bağımsız, açık kaynaklı bir yardımcı araçtır.
- *ASUS*, *ROG*, *Republic of Gamers* ve ilgili logolar ASUSTeK Computer Inc. firmasının tescilli markalarıdır.
- Proje kaynak kodu [MIT Lisansı](LICENSE) ile lisanslanmıştır.
