# Kadir DPI

Windows için küçük bir yerel proxy. Listedeki sitelere (varsayılan: Discord) giden bağlantılarda, site adına bakarak engelleme yapan DPI sistemlerini aşmayı amaçlar.

- Yönetici yetkisi ve sürücü gerektirmez, dış paket kullanmaz.
- TLS şifresini çözmez, sertifika kurmaz.
- Yalnızca `domains.txt` içindeki siteler araçtan geçer, geri kalan trafik doğrudan gider.

## Kurulum

[.NET 10 SDK](https://dotnet.microsoft.com/download) gerekir.

```powershell
dotnet publish -c Release --no-self-contained -o app
.\app\kadir-dpi.exe
```

Kapatmak için pencerede Ctrl+C'ye bas.

| Seçenek | Ne yapar |
| --- | --- |
| (yok) | Proxy'yi başlatır ve Windows'un otomatik proxy ayarına ekler, kapanınca geri alır |
| `--no-system` | Proxy'yi başlatır, Windows ayarına dokunmaz (`127.0.0.1:8881`) |
| `--test` | Discord'a doğrudan ve her yöntemle bağlanıp sonucu yazar |

Site eklemek için `app\domains.txt` dosyasını düzenleyip aracı yeniden başlat.

## Nasıl çalışır

Bağlantının ilk paketi (TLS ClientHello) site adını açık halde taşır. Araç bu paketi adın ortasından böler ve sunucudan yanıt gelene kadar şu yöntemleri sırayla dener:

| Yöntem | Açıklama |
| --- | --- |
| `RecordSplit` | Paketi iki ayrı TLS kaydına böler |
| `Disorder` | İlk parçayı TTL=1 ile gönderir, parçalar DPI'a ters sırada ulaşır |
| `RecordDisorder` | İkisini birlikte uygular |
| `TcpSplit` | Yalnızca TCP düzeyinde böler |

Çalışan yöntem, araç açık kaldığı sürece site başına hatırlanır. Site adresleri şifreli DNS (DoH) ile Cloudflare'dan, olmazsa Google'dan sorulur. İkisine de ulaşılamazsa sistem DNS'i kullanılır.

## Sınırlar

- Yöntemler Discord sunucularıyla test edildi, ancak etkin bir DPI engeline karşı henüz doğrulanmadı.
- Yalnızca 443 portundaki TLS bağlantılarını kapsar. Discord sesli sohbetinin UDP trafiği araçtan geçmez.
- IP adresi üzerinden yapılan engelleri aşmaz.
- Windows proxy ayarını dikkate almayan programlar etkilenmez.
- VPN değildir, IP adresini gizlemez.

## Lisans

[MIT](LICENSE)
