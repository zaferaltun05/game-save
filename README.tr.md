# GameSave — Kartuş Kasası

> **C# / .NET 10**, **SQLite** ve **SHA-256 içerik adreslemeli kasa** ile geliştirilmiş yerel, sürümlü ve bozulmaya karşı korumalı oyun kayıt yedekleme aracı.

English documentation: [README.md](README.md)

![GameSave Koyu Arayüz (EN)](docs/screenshots/vault-dark-en.png)

## Neden GameSave?
Bulut eşitleme sistemleri oyun çöktüğünde bozulmuş veya 0 bayta düşmüş kayıt dosyalarını sağlıklı kayıtların üzerine yazabilir ve çoğu zaman çoklu sürüm geçmişi sunmaz. **GameSave** hiçbir harici başlatıcı API'si çağırmadan tamamen yerel çalışır:
- **SHA-256 Tekilleştirme:** Dosyaları sıkıştırılmış SHA-256 blok deposunda (`vault/blobs/<ab>/<sha256>.gz`) saklar; değişmeyen dosyalar ek yer kaplamaz.
- **Bozuk Kayıt Koruması:** Yeni anlık görüntüyü son sağlıklı kayıtla karşılaştırarak 0 bayt kesilmeleri, %80 üzeri boyut düşüşlerini ve %50 üzeri dosya kaybını `Bozulma Uyarısı` olarak işaretler; sağlıklı geçmişin silinmesini engeller.
- **Ön-Yedekli Güvenli Geri Yükleme:** Canlı kayıt klasörüne dokunmadan önce gereken tüm blokların SHA-256 bütünlüğünü doğrular, dosya fark önizlemesi sunar, canlı klasörün otomatik `Pre-Restore` güvenlik yedeğini alır ve atomik olarak geri yükler.
- **Çevrimdışı Başlatıcı Keşfi:** Steam (`libraryfolders.vdf`, `appmanifest_*.acf`) ve Epic Games (`Manifests/*.item`) yerel bildirimlerini salt okunur tarar.
- **ZIP Dışa Aktarma ve Kasa Denetimi:** Herhangi bir sürümü `.zip` olarak dışa aktarabilir ve tüm kasayı tek tıkla SHA-256 denetiminden geçirebilirsiniz.
- **İki Dil ve İki Tema:** İngilizce (varsayılan) ve Türkçe, Koyu ve Açık tema.

![GameSave Açık Arayüz (TR)](docs/screenshots/vault-light-tr.png)

## Hızlı Başlangıç
```powershell
dotnet build GameSave.sln -c Release
dotnet test GameSave.sln -c Release
dotnet run --project src/GameSave.App/GameSave.App.csproj -- --port 43210
```

## Paketleme ve Duman Testi
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Version 1.0.0 -SmokeTest
```

## Lisans
[MIT](LICENSE)
