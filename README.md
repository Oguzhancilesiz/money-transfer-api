# Para Transferi API'si

[![CI](https://github.com/Oguzhancilesiz/money-transfer-api/actions/workflows/ci.yml/badge.svg)](https://github.com/Oguzhancilesiz/money-transfer-api/actions/workflows/ci.yml)

🇬🇧 [English](README.en.md)

Hesaplar arasında para taşıyan küçük bir bankacılık API'si. Az özellik var, ama para taşımanın zor tarafı eksiksiz ele alındı: aynı istek iki kez gelirse, elli istek aynı anda gelirse ya da bağlantı işlemin ortasında koparsa para ne kaybolur ne de çoğalır.

**.NET 10 · ASP.NET Core Minimal API · EF Core · SQL Server 2022 · Docker · xUnit · Testcontainers**

> Bu bir portföy projesidir. Gerçek bir bankayla ilgisi yoktur, gerçek veri içermez. IBAN'lardaki `99999` banka kodu uydurmadır.

## Hangi sorunu nasıl çözüyor?

| Sorun | Çözüm |
|---|---|
| İstemci cevabı alamayıp isteği tekrar gönderirse para iki kez gider | Her para hareketi `Idempotency-Key` ister. Anahtar, transferle aynı satırda ve aynı transaction'da saklanır; benzersiz indeks ikinci kaydı imkânsız kılar. Tekrar gelen istek ilk cevabı alır. |
| Aynı anda gelen iki istek aynı bakiyeyi harcar | İki hesap da `UPDLOCK` ile kilitlenir. Bakiye ve günlük limit kontrolü kilit altında yapılır. |
| A→B ve B→A aynı anda çalışınca deadlock olur | Kilitler her zaman aynı sırada (hesap id'sine göre) alınır. |
| Bakiye değişir ama nedeni bulunamaz | Çift kayıtlı defter: her transfer, toplamı sıfır olan iki satır yazar. Her satırda işlem sonrası bakiye de durur. |
| Biri geçmişi değiştirir | Defter yalnızca eklemeye açıktır. `UPDATE` ve `DELETE` veritabanı trigger'ı ile engellenir. Hata, ters kayıtla (reversal) düzeltilir. |
| Koddaki bir hata hesabı eksiye düşürür | Veritabanındaki `CHECK` kısıtı son savunma hattıdır. |
| `COMMIT` sırasında bağlantı kopar, sonuç bilinmez | İşlem otomatik tekrar denenir. İlk deneme başarılıysa anahtar bulunur ve para ikinci kez gitmez. |

## Bir transfer nasıl işler?

```mermaid
sequenceDiagram
    participant I as İstemci
    participant A as API
    participant D as SQL Server
    I->>A: POST /transfers + Idempotency-Key
    A->>D: Bu anahtar daha önce kullanıldı mı?
    Note over A,D: Kullanıldıysa ilk cevap döner
    A->>D: BEGIN TRANSACTION
    A->>D: İki hesabı sabit sırayla kilitle (UPDLOCK)
    A->>D: Anahtarı kilit altında tekrar kontrol et
    A->>A: Kurallar: durum, para birimi, limitler, bakiye
    A->>D: Transfer + 2 defter satırı + yeni bakiyeler
    A->>D: COMMIT
    A->>I: 201 Created
```

Reddedilen istekler de (örneğin yetersiz bakiye) sebebiyle birlikte kaydedilir. Aynı anahtarla tekrar denenen bir istek, sonradan hesaba para gelse bile kendiliğinden gerçekleşmez; müşterinin yeni bir istek göndermesi gerekir.

## Çalıştırma

Docker, curl ve jq yeterli.

```bash
cp .env.example .env        # içine kendi seçtiğin bir şifre yaz
docker compose up --build -d
./demo.sh                   # tüm akışı uçtan uca gösterir
```

Tıklayarak denemek için: <http://localhost:8080> · API dokümantasyonu: <http://localhost:8080/docs>

`demo.sh` çıktısından bir bölüm. Aynı istek üç kez gönderiliyor, para bir kez gidiyor:

```text
3. Ayşe sends 250.50 TRY to Mehmet, three times with the same idempotency key
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}
{"id":"01a2bd47-4397-7a83-a9c2-9ad9a0d6d081","status":"Completed","amount":250.50}

4. The money moved once
Ayşe: 749.50
```

## Uç noktalar

| Metot | Yol | Rol | Açıklama |
|---|---|---|---|
| POST | `/api/v1/accounts` | müşteri | Hesap açar, IBAN üretir |
| GET | `/api/v1/accounts` | müşteri | Hesaplarım |
| GET | `/api/v1/accounts/{id}` | müşteri | Hesap ve bakiye |
| GET | `/api/v1/accounts/{id}/statement` | müşteri | Hesap hareketleri, sayfalı |
| POST | `/api/v1/transfers` 🔑 | müşteri | IBAN'a para gönderir |
| GET | `/api/v1/transfers/{id}` | taraflar, personel | Transfer detayı |
| POST | `/api/v1/accounts/{id}/deposits` 🔑 | gişe | Nakit yatırma |
| POST | `/api/v1/transfers/{id}/reversal` 🔑 | gişe | Transferi geri alır |
| PUT | `/api/v1/accounts/{id}/status` | gişe | Hesabı dondurur veya açar |
| GET | `/api/v1/reconciliation` | denetçi | Bütün bakiyeleri defterle karşılaştırır |
| GET | `/health/live`, `/health/ready` | herkes | Sağlık kontrolü |

🔑 `Idempotency-Key` başlığı zorunlu. Hatalar RFC 9457 `problem+json` biçimindedir ve `insufficient_funds` gibi sabit bir `code` taşır.

## Testler

```bash
dotnet test
```

Entegrasyon testleri, Testcontainers ile başlatılan **gerçek bir SQL Server** üzerinde çalışır. Bellek içi veritabanlarında kilit olmadığı için eşzamanlılık hakkında bir şey kanıtlayamazlar. Öne çıkanlar:

- 1.000 TL'lik hesaptan aynı anda 50 adet 100 TL'lik transfer: tam 10 tanesi başarılı, bakiye 0.
- Aynı anahtarla aynı anda 30 istek: tek transfer, 30 aynı cevap.
- Zıt yönlerde aynı anda 100 transfer: SQL Server'ın kendi sayacına göre 0 deadlock.
- 5 hesap arasında 300 rastgele transfer: toplam para değişmiyor, mutabakat temiz.

Testlerin hatayı gerçekten yakaladığını da denedim: `UPDLOCK` kaldırılınca 6 eşzamanlılık testinin 4'ü, kilit sırası kaldırılınca 2'si başarısız oluyor.

## Güvenlik

- JWT ile kimlik doğrulama, role göre yetki. Müşteri başkasının hesabını sorarsa `404` alır, yani hesabın var olduğunu da öğrenemez.
- Depoda hiçbir şifre veya anahtar yok. Production ortamında `Jwt:SigningKey` verilmezse uygulama açılmaz.
- Loglarda IBAN, tutar ve müşteri bilgisi yok, yalnızca kayıt id'leri var. Tek istisna: hesap dondurma, işlemi yapan personelin id'siyle loglanır.
- Kullanıcı başına istek sınırı, 16 KB gövde sınırı, root olmayan container kullanıcısı.
- Bilinen güvenlik açığı olan bir NuGet paketi derlemeyi durdurur.

`/dev/token` yalnızca Development ortamında açılır ve bankanın kimlik sağlayıcısının yerini tutar.

## Kod yapısı

```text
src/MoneyTransfer.Domain          Kurallar: hesap, transfer, defter, limitler, IBAN. Hiçbir pakete bağımlı değil.
src/MoneyTransfer.Infrastructure  Transaction ve kilitleme (TransferService), veritabanı modeli, mutabakat
src/MoneyTransfer.Api             HTTP uç noktaları, kimlik doğrulama, hata biçimi
tests/                            Birim ve entegrasyon testleri
```

Okumaya [`TransferService.cs`](src/MoneyTransfer.Infrastructure/TransferService.cs) dosyasından başlayabilirsin.

## Bilinçli tercihler ve sınırlar

- **Kötümser kilit:** Bir hesaba yoğun istek geldiğinde iyimser kilit sürekli çakışma ve tekrar üretir. Burada istekler kısa süre sırada bekler.
- **Bakiye hesap satırında da tutulur:** Defterden her seferinde toplamak yavaştır. İkisinin tutarlılığını mutabakat uç noktası kanıtlar.
- **Kasa hesabı darboğazdır:** Bütün nakit yatırmalar para birimi başına tek bir kasa hesabını kilitler. Büyük ölçekte kasa, şube bazında bölünür.
- **Kapsam dışı:** FAST/EFT ve diğer bankalar, döviz çevirme, ücretler, bildirimler. Production için ayrıca kurumsal kimlik sağlayıcı, en az yetkili veritabanı kullanıcısı, metrikler ve değiştirilemez denetim kaydı gerekir.

## Lisans

[MIT](LICENSE)
