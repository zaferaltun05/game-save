<p align="center"><img src="assets/logo.svg" alt="GameSave logosu" width="96" height="96"></p>

# GameSave

Oyun kayıtlarını kendi bilgisayarında, kendiliğinden yedekler. Oyunun yazmayı bitirmesini bekler, dönüm noktalarını sonsuza
kadar saklar, iki kayıt arasındaki farkı gösterir ve eski bir kaydı ya tamamen geri yükler ya da hiç dokunmaz.

[English](README.md) · [Kullanım kılavuzu (İngilizce)](docs/USER_GUIDE.md) · [Mimari](docs/ARCHITECTURE.md) · [Sınırlar](docs/KNOWN_LIMITATIONS.md) · [Güvenlik](SECURITY.md) · [Değişiklikler](CHANGELOG.md)

![Bir oyunun kayıtları ve fark edilen bir çökme](docs/screenshots/vault-light-tr.png)

## Neler yapar?

- **Kayıt klasörünü izler.** Değişiklikten sonra kısa bir sessizlik bekler. Oyun bir dosyayı hâlâ yazmak için açık tutuyorsa
  veya okuma sırasında bir şey değişirse deneme atılır ve yeniden yapılır. Yarım yazılmış bir durum asla saklanmaz.
- **Oyunu rahatsız etmez.** Dosyalar, oyun onları aynı anda yazabilecek, adlandırabilecek ve silebilecek şekilde okunur.
- **Önemli olanı saklar.** Sabitlenen ve elle alınan kayıtlar asla otomatik silinmez. Otomatik olanlardan son *n* tanesi ve
  belirli bir süre günde bir tanesi kalır. Daha küçük bir sınırı kabul etmeden önce kaç kaydın silineceği gösterilir.
- Dönüm noktaları için **not ve etiket**, arama ile birlikte.
- İki kayıt veya bir kayıt ile klasörün şu anki hâli arasındaki **farkı gösterir:** eklenen, silinen, değişen ve adı değişen
  dosyalar; metin dosyalarında değişen satırlar.
- **Ya hep ya hiç geri yükler.** Önce ne olacağını görürsün. Tüm içerik denetlenir, henüz kaydedilmemiş durum kaydedilir;
  ortada bir şey ters giderse, elektrik kesilse bile, eski durum geri gelir.
- **Bozuk kayıtları tanır:** boşalan dosyalar, sıfır baytla dolu dosyalar, ani küçülme, eksik dosyalar. Bunlar işaretlenir ve
  sağlam kayıtları asla dışarı itmez.
- **Her içeriği bir kez saklar,** sıkıştırılmış ve SHA-256 değeriyle adlandırılmış olarak. Bozulan içerik bulunur; aynı dosya
  hâlâ duruyorsa sonraki yedek onu onarır.
- Steam ve Epic **oyunlarını** yerel dosyalarından **bulur**, sekiz oyunun kayıt klasörünü bilir.
- Türkçe ve İngilizce, koyu ve açık tema.

| İki kayıt arasındaki fark | Geri yüklemeden önce | İngilizce, koyu |
|---|---|---|
| ![Fark](docs/screenshots/compare-dark-tr.png) | ![Geri yükleme](docs/screenshots/restore-light-en.png) | ![İngilizce](docs/screenshots/vault-dark-en.png) |

## Başlatma

**Paket (Windows, 64 bit):** ZIP dosyasını [sürümler sayfasından](https://github.com/zaferaltun05/game-save/releases) indir,
`SHA256SUMS.txt` ile karşılaştır, aç ve `GameSave.exe` dosyasını çalıştır. Program imzalı değildir; SmartScreen uyarabilir. Kurulum gerekmez. Sayfa
tarayıcında, yalnızca GameSave penceresinde gösterilen bağlantıyla açılır. Siyah pencereyi açık bırak: GameSave yalnızca çalışırken izler. Yedekler programın
yanındaki `vault` klasöründedir.

**Kaynak kod:** .NET 10 SDK ile

```powershell
dotnet run --project src/GameSave.App -c Release
```

`--help` seçenekleri listeler; örneğin `--vault D:\Yedekler` veya `--port 0`.

## Geliştirme

```powershell
dotnet test -c Release                      # 117 test
npm ci                                      # yalnızca arayüz kontrolü için
dotnet build -c Release; npm run test:ui    # gerçek Chrome'da 17 kontrol; Edge için BROWSER_CHANNEL=msedge
powershell -File scripts/package.ps1 -SmokeTest
```

.NET 10 üzerinde C#, SQLite ve çatı kullanmayan bir sayfa. Programdaki tek paket Microsoft.Data.Sqlite'tır.

## Nasıl geliştirildi?

GameSave, insan yönlendirmesiyle yapay zekâ kodlama ajanları (Claude Code ve Antigravity) kullanılarak geliştirildi. İnceleme notları: [docs/REVIEW.md](docs/REVIEW.md).

## Lisans

[MIT](LICENSE) · [Üçüncü taraf bildirimleri](THIRD_PARTY_NOTICES.md)
