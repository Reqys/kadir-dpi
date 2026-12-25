# Kadir DPI

<img src="logo.png" alt="Kadir DPI logosu" width="160">

Windows için küçük bir yerel proxy. Listedeki sitelere (varsayılan: Discord) giden bağlantılarda, site adına bakarak engelleme yapan DPI sistemlerini aşmayı amaçlar.

- Yönetici yetkisi ve sürücü gerektirmez, dış paket kullanmaz.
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

## Discord ayarı

Discord'un güncelleyicisi engele takılırsa uygulama `Update failed` ekranında kalır. Araç bunu önlemek için `%APPDATA%\discord\settings.json` dosyasına `DESKTOP_TTI_UPDATE_CHECK_DEADLINE_MS: 5000` ekler: Discord güncelleme sunucusuna ulaşamazsa kurulu sürümle açılır. Araç kapanınca bu ayar kalır, istersen satırı elle silebilirsin. `--no-system` ile çalıştırınca dosyaya dokunulmaz.

## Sınırlar

- Discord'un engelli olduğu bir ağda çalıştığı bildirildi, ancak her operatörde çalışacağı garanti değildir.
- Discord'un güncelleyicisi proxy kullanmaz. Engelli ağda Discord açılır ama kendini güncelleyemez.
- Yalnızca TLS bağlantılarını kapsar. Discord sesli sohbetinin UDP trafiği araçtan geçmez.
- IP adresi üzerinden yapılan engelleri aşmaz.
- Windows proxy ayarını dikkate almayan programlar etkilenmez.
- VPN değildir, IP adresini gizlemez.

## Lisans

[MIT](LICENSE)
