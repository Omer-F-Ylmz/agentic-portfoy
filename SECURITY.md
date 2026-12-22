# Güvenlik

## Açık bildirme

Bir açık bulursanız herkese açık bir issue açmayın. GitHub'da bu deponun **Security → Report a vulnerability** bölümünden özel bildirim gönderin. Hangi projede olduğunu, adımları ve beklenen etkiyi yazmanız yeterli.

Desteklenen sürüm: her projenin son sürümü.

## Projelerin güvenlik incelemeleri

| Proje | İnceleme |
|---|---|
| Esnaf Asistanı | [docs/security-review-p1.md](docs/security-review-p1.md) |
| TrBiz MCP | [docs/security-review-p2.md](docs/security-review-p2.md) |
| AVCI | [docs/security-review-p3.md](docs/security-review-p3.md) |
| PR İnceleme Ajanı | [docs/security-review-p4.md](docs/security-review-p4.md) |
| Nöbetçi | [docs/security-review-p5.md](docs/security-review-p5.md) |

Her inceleme iki aşamalıdır: önce tehdit modeli ve kendi incelememiz, sonra kodu görmemiş ayrı bir model oturumunun incelemesi. İkincisi her projede birincinin kaçırdığı gerçek açıklar buldu; belgeler bunları da açıkça yazar. Bunlar insan sızma testinin yerine geçmez.

## Anahtarlar

Depoda, CI'da ve GitHub Secrets'ta hiçbir API anahtarı yoktur. Bütün testler ve CI anahtarsız çalışır. Canlı model ölçümleri yalnız geliştirici makinesinde, anahtarı işletim sisteminin kullanıcı ortamından okuyarak yapılır.
