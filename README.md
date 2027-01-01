# Kadir DPI

<img src="logo.png" alt="Kadir DPI logosu" width="160">

Windows için küçük bir yerel proxy. Listedeki sitelere (varsayılan: Discord) giden bağlantılarda, site adına bakarak engelleme yapan DPI sistemlerini aşmayı amaçlar.

- Sürücü gerektirmez, dış paket kullanmaz. Yönetici yetkisi yalnızca Roblox için gereken doğrudan modda gerekir.
- TLS şifresini çözmez, sertifika kurmaz.
- Yalnızca `domains.txt` içindeki siteler araçtan geçer, geri kalan trafik doğrudan gider.

## Kurulum

1. [Releases](https://github.com/Reqys/kadir-dpi/releases/latest) sayfasından `kadir-dpi.exe` dosyasını indirip bir klasöre koy. .NET kurmak gerekmez (Windows 10/11, 64 bit).
2. Çift tıkla ve pencereyi açık bırak. Exe imzasız olduğu için Windows SmartScreen uyarı verebilir.
3. Kapatmak için pencerede Ctrl+C'ye bas.

Engeli ölçmek için aynı klasörde terminal açıp `.\kadir-dpi.exe --test` çalıştır.

### Kaynaktan derleme

[.NET 10 SDK](https://dotnet.microsoft.com/download) gerekir.

```powershell
dotnet publish -c Release --no-self-contained -o app
.\app\kadir-dpi.exe
```

| Seçenek | Ne yapar |
| --- | --- |
| (yok) | Proxy'yi başlatır ve Windows'un otomatik proxy ayarına ekler, kapanınca geri alır |
| `--no-system` | Proxy'yi başlatır, Windows ayarına dokunmaz (`127.0.0.1:8881`) |
| `--no-direct` | Doğrudan modu açmaz, `hosts` dosyasına dokunmaz |
| `--test` | Discord'a doğrudan ve her yöntemle bağlanıp sonucu yazar |

Site eklemek için exe'nin yanında oluşan `domains.txt` dosyasını düzenleyip aracı yeniden başlat.

## Nasıl çalışır

Bağlantının ilk paketi (TLS ClientHello) site adını açık halde taşır. Araç bu paketi adın ortasından böler ve sunucudan yanıt gelene kadar şu yöntemleri sırayla dener:

| Yöntem | Açıklama |
| --- | --- |
| `RecordSplit` | Paketi iki ayrı TLS kaydına böler |
| `Disorder` | İlk parçayı TTL=1 ile gönderir, parçalar DPI'a ters sırada ulaşır |
| `RecordDisorder` | İkisini birlikte uygular |
| `TcpSplit` | Yalnızca TCP düzeyinde böler |

Çalışan yöntem, araç açık kaldığı sürece site başına hatırlanır. Site adresleri şifreli DNS (DoH) ile Cloudflare'dan, olmazsa Google'dan sorulur. İkisine de ulaşılamazsa sistem DNS'i kullanılır.

## Proxy kullanmayan programlar (Roblox)

Roblox'un kurucusu ve oyunu Windows proxy ayarını okumaz. `domains.txt` içinde `roblox.com` açıksa ve araç **yönetici olarak** çalıştırılırsa doğrudan mod devreye girer:

- Roblox adları `hosts` dosyasına `127.0.0.1` olarak yazılır, araç kapanınca silinir.
- Araç `127.0.0.1:443` üzerinde dinler, gelen bağlantıyı site adına göre aynı yöntemlerle iletir.

Yönetici yetkisi yoksa bu mod kapalı kalır, tarayıcı yine çalışır. `hosts` dosyası `*.roblox.com` gibi joker kabul etmediği için adlar tek tek tanımlıdır; eksik kalan bir ad olursa exe'nin yanına `direct.txt` açıp her satıra bir ad yaz. Araç düzgün kapatılmazsa satırlar `hosts` dosyasında kalır; aracı yeniden açıp Ctrl+C ile kapatmak temizler.

## Discord ayarı

Discord'un güncelleyicisi engele takılırsa uygulama `Update failed` ekranında kalır. Araç bunu önlemek için `%APPDATA%\discord\settings.json` dosyasına `DESKTOP_TTI_UPDATE_CHECK_DEADLINE_MS: 5000` ekler: Discord güncelleme sunucusuna ulaşamazsa kurulu sürümle açılır. Araç kapanınca bu ayar kalır, istersen satırı elle silebilirsin. `--no-system` ile çalıştırınca dosyaya dokunulmaz.

## Sınırlar

- Discord'un engelli olduğu bir ağda çalıştığı bildirildi, ancak her operatörde çalışacağı garanti değildir.
- Discord'un güncelleyicisi proxy kullanmaz. Engelli ağda Discord açılır ama kendini güncelleyemez.
- Yalnızca TLS bağlantılarını kapsar. Discord sesli sohbetinin UDP trafiği araçtan geçmez.
- IP adresi üzerinden yapılan engelleri aşmaz.
- Windows proxy ayarını dikkate almayan programlardan yalnızca Roblox doğrudan modla kapsanır.
- VPN değildir, IP adresini gizlemez.

## Lisans

[MIT](LICENSE)
