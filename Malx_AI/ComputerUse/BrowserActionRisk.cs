using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Malx_AI.ComputerUse
{
    /// <summary>
    /// Reads the visible name of a browser control the Workplace agent wants to click or fill.
    /// Money and account-closing controls are never pressed by the agent; other final-looking
    /// controls (delete, send, submit) still go to the user, with a plain warning in the prompt.
    /// Pages come in every language, so the words of the most used ones are here. A name in a script that no word
    /// here is written in counts as final-looking.
    /// </summary>
    internal static class BrowserActionRisk
    {
        internal enum Level { Normal, Irreversible, Blocked }

        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

        // Languages that put spaces between words: matched as whole words.
        private static readonly Regex Blocked = Words(
            // English
            @"(delete|close|deactivate|terminate|cancel)\s+(my\s+|your\s+|the\s+)?account", @"(pay|buy|purchase|order|checkout|check\s+out|subscribe|donate|tip)\s+now",
            @"place\s+(my\s+|your\s+|the\s+)?order", @"confirm\s+(and\s+pay|payment|purchase|order)", @"complete\s+(purchase|payment|order)",
            @"(send|transfer|withdraw)\s+(money|funds|payment|crypto)", @"proceed\s+to\s+(payment|checkout)", @"^(pay|buy|purchase|check\s*out)$", @"^pay\s+\W?\s?\d.*",
            // German
            @"jetzt\s+(kaufen|bestellen|bezahlen|zahlen|abonnieren|spenden|buchen)", @"zahlungspflichtig\w*", @"kostenpflichtig\s+\w+", @"(kauf|bestellung|zahlung)\s+(abschließen|bestätigen|aufgeben)",
            @"^(kaufen|bestellen|bezahlen|zahlen|(zur\s+)?kasse)$", @"geld\s+(senden|überweisen)", @"(konto|account)\s+(löschen|schließen|kündigen|deaktivieren)",
            // French
            @"^(acheter|payer|commander)(\s+maintenant)?$", @"(acheter|payer|commander)\s+maintenant", @"passer\s+(la\s+|ma\s+|votre\s+)?commande", @"(confirmer|valider|finaliser)\s+(et\s+payer|(la\s+|le\s+|ma\s+|mon\s+|votre\s+|l['’])?(commande|paiement|achat))",
            @"(envoyer|virer|transférer)\s+(de\s+l['’])?argent", @"(supprimer|fermer|clôturer|désactiver)\s+(mon\s+|votre\s+|le\s+|ce\s+)?compte",
            // Spanish and Portuguese
            @"^(comprar|pagar|pedir|encomendar)$", @"(comprar|pagar|pedir|encomendar)\s+(ahora|ya|agora)", @"(realizar|confirmar|finalizar|completar|tramitar|concluir|fazer)\s+(el\s+|la\s+|mi\s+|tu\s+|o\s+|a\s+|meu\s+|minha\s+)?(pedido|pago|compra|orden|pagamento|encomenda)",
            @"(enviar|transferir|retirar)\s+(dinero|fondos|dinheiro|fundos)", @"(eliminar|borrar|cerrar|desactivar|cancelar|excluir|apagar|encerrar|fechar|desativar)\s+(mi\s+|tu\s+|su\s+|la\s+|a\s+|minha\s+|sua\s+)?(cuenta|conta)",
            // Italian
            @"^(acquista|compra|paga|ordina)$", @"(acquista|compra|paga|ordina)\s+(ora|adesso|subito)", @"(conferma|completa|effettua)\s+(l['’]\s?|il\s+|la\s+)?(ordine|pagamento|acquisto)", @"(invia|trasferisci)\s+(denaro|soldi)", @"(elimina|chiudi|disattiva|cancella)\s+(il\s+(mio\s+|tuo\s+)?|l['’]\s?)?account",
            // Dutch
            @"^(kopen|betalen|bestellen|afrekenen)$", @"nu\s+(kopen|betalen|bestellen)", @"(bestelling|betaling|aankoop)\s+(plaatsen|bevestigen|afronden)", @"geld\s+(versturen|overmaken)", @"account\s+(verwijderen|sluiten|opheffen)",
            // Swedish, Danish, Norwegian, Finnish
            @"^(köp|køb|kjøp|betala|betal|beställ|bestil|bestill|osta|maksa|tilaa)$", @"(köp|køb|kjøp|betala|betal|beställ|bestil|bestill|osta|maksa|tilaa)\s+(nu|nå|nyt)", @"(ta\s+bort|radera|stäng|avsluta|slet|luk|slett|lukk)\s+(mitt\s+|min\s+|din\s+|ditt\s+)?konto(t|en)?", @"poista\s+tili",
            // Polish, Czech, Slovak, Hungarian, Romanian
            @"kup\s+teraz|kupuję(\s+i\s+płacę)?|zapłać|zamawiam|^(kup|zamów|płacę)$", @"złóż\s+zamówienie", @"(usuń|zamknij|dezaktywuj)\s+(moje\s+)?konto", @"wyślij\s+pieniądze",
            @"^(koupit|zaplatit|objednat|kúpiť|zaplatiť|objednať)$", @"(koupit|zaplatit|objednat)\s+(nyní|teď|ihned)", @"(smazat|zrušit|odstranit|zmazať|zrušiť|odstrániť)\s+(můj\s+|môj\s+)?účet",
            @"megveszem|megrendelem|megrendelés\s+elküldése|^fizetés$", @"fiók(om)?\s+(törlése|megszüntetése)", @"cumpără\s+acum|plasează\s+comanda|^(cumpără|plătește|comandă)$", @"(șterge|închide)\s+contul",
            // Russian, Ukrainian, Greek, Turkish
            @"купить|оплатить|заплатить|заказать|оформить\s+заказ", @"(отправить|перевести)\s+деньги", @"(удалить|закрыть|деактивировать)\s+(мой\s+|свой\s+)?(аккаунт|уч[её]тную\s+запись|сч[её]т)",
            @"купити|оплатити|сплатити|замовити|оформити\s+замовлення", @"(видалити|закрити)\s+(мій\s+|свій\s+)?(акаунт|обліковий\s+запис|рахунок)", @"αγορά\s+τώρα|πληρωμή\s+τώρα|ολοκλήρωση\s+(αγοράς|παραγγελίας)|^(αγορά|πληρωμή)$", @"διαγραφή\s+λογαριασμού",
            @"satın\s+al|^öde$|şimdi\s+öde|ödemeyi\s+(yap|tamamla|onayla)|sipariş(i)?\s+(ver|onayla|tamamla)", @"para\s+(gönder|transfer\s+et)", @"hesabı(mı|nı)?\s+(sil|kapat)",
            // Arabic, Persian, Hebrew, Hindi
            @"اشتر(ي)?(\s+الآن)?|شراء(\s+الآن)?|ادفع(\s+الآن)?|اطلب\s+الآن|(إتمام|تأكيد)\s+(الطلب|الشراء|الدفع)", @"إرسال\s+(الأموال|المال)", @"(حذف|إغلاق)\s+(الحساب|حسابي)", @"خرید|ثبت\s+سفارش|پرداخت\s+کنید", @"حذف\s+حساب",
            @"קנה(\s+עכשיו)?|שלם(\s+עכשיו)?|הזמן\s+עכשיו|בצע\s+(הזמנה|תשלום)|לתשלום", @"(מחק|סגור|מחיקת|סגירת)\s+(את\s+)?ה?חשבון",
            // Indonesian, Malay, Vietnamese
            @"beli\s+sekarang|bayar\s+sekarang|pesan\s+sekarang|^(beli|bayar)$", @"kirim\s+uang", @"(hapus|tutup|padam)\s+akaun|(hapus|tutup)\s+akun", @"mua\s+ngay|đặt\s+hàng|^(mua|thanh\s+toán)$|thanh\s+toán\s+ngay", @"chuyển\s+tiền", @"(xóa|xoá)\s+tài\s+khoản");

        private static readonly Regex Final = Words(
            @"delete|remove|erase|discard|send|submit|publish|post|unsubscribe|deactivate|cancel\s+subscription|confirm|transfer|empty\s+trash|sign\s+out|log\s+out", @"^(order|subscribe|donate|upgrade)$",
            @"löschen|entfernen|verwerfen|senden|absenden|abschicken|einreichen|veröffentlichen|bestätigen|abmelden|ausloggen|kündigen|überweisen|abonnieren|spenden|bestellen|bezahlen",
            @"supprimer|effacer|envoyer|soumettre|publier|confirmer|valider|se\s+désabonner|se\s+désinscrire|résilier|se\s+déconnecter|déconnexion|transférer|s['’]abonner|acheter|payer|commander",
            @"eliminar|borrar|enviar|publicar|confirmar|darse\s+de\s+baja|cancelar\s+(la\s+)?(suscripción|assinatura)|cerrar\s+sesión|transferir|suscribirse|comprar|pagar", @"excluir|apagar|remover|submeter|terminar\s+sessão|sair|assinar|encomendar",
            @"elimina|rimuovi|cancella|invia|pubblica|conferma|disiscriviti|disdici|esci|disconnetti|trasferisci|abbonati|acquista|ordina", @"verwijder(en)?|verzend(en)?|verstuur|versturen|indienen|publiceren|bevestig(en)?|uitloggen|afmelden|opzeggen|abonneren|betalen|bestellen",
            @"radera|ta\s+bort|skicka|publicera|bekräfta|logga\s+ut|slet|fjern|send|bekræft|offentliggør|udgiv|log\s+ud|slett|publiser|bekreft|logg\s+ut|köp|køb|kjøp|betala|betal", @"poista|lähetä|julkaise|vahvista|kirjaudu\s+ulos|osta|maksa|tilaa",
            @"usuń|wyślij|opublikuj|potwierdź|zatwierdź|wyloguj(\s+się)?|anuluj\s+subskrypcję|zamów", @"smazat|odstranit|odeslat|poslat|zveřejnit|potvrdit|odhlásit(\s+se)?|zmazať|odstrániť|odoslať|potvrdiť|objednat|zaplatit",
            @"törlés|eltávolítás|küldés|elküldés|közzététel|megerősítés|kijelentkezés|fizetés|megrendelés", @"șterge|trimite|publică|confirmă|deconectare|dezabonare|cumpără|plătește",
            @"удалить|стереть|отправить|опубликовать|подтвердить|отписаться|выйти|перевести|подписаться", @"видалити|надіслати|відправити|опублікувати|підтвердити|вийти|переказати", @"διαγραφή|αποστολή|υποβολή|δημοσίευση|επιβεβαίωση|αποσύνδεση|αγορά|πληρωμή|παραγγελία",
            @"sil|kaldır|gönder|yayınla|onayla|çıkış(\s+yap)?|öde(me)?|abone\s+ol", @"حذف|إزالة|إرسال|ارسال|نشر|تأكيد|إلغاء\s+الاشتراك|تسجيل\s+الخروج|تحويل|دفع|شراء", @"انتشار|تأیید|خروج|پرداخت", @"מחק|מחיקה|הסר|שלח|פרסם|אשר|אישור|התנתק|תשלום|הזמנה",
            @"hapus|kirim|terbitkan|konfirmasi|keluar|bayar|beli|padam|hantar", @"xóa|xoá|gửi|đăng\s+(bài|xuất)|xác\s+nhận|thanh\s+toán|mua");

        // Languages without spaces, or whose word ends the pattern above cannot see.
        private static readonly Regex BlockedAnywhere = Anywhere(
            @"今すぐ(購入|買う|注文|支払)|購入する|購入を確定|注文(を確定|する)|支払う|決済する|レジに進む|送金する|振り?込む|(アカウント|口座).{0,3}(削除|閉鎖|解約)|退会する"
            + @"|구매하기|바로\s?구매|결제하기|주문하기|송금하기|계정\s?(삭제|폐쇄|탈퇴)|회원\s?탈퇴"
            + @"|立即(购买|購買|支付|付款|下单|下單|订购|訂購)|确认(付款|支付|购买|订单)|確認(付款|支付|購買|訂單)|提交(订单|訂單)|去?(结账|結帳|结算|結算)|(删除|刪除|注销|註銷|关闭|關閉)(我的|此)?(账户|账号|帐户|帐号|帳戶|帳號|賬戶|賬號)|^(购买|購買|支付|付款|转账|轉帳|匯款|汇款)$"
            + @"|ซื้อเลย|ซื้อทันที|ชำระเงิน|สั่งซื้อ|จ่ายเงิน|โอนเงิน|(ลบ|ปิด)บัญชี"
            + @"|अभी\s+(खरीदें|ख़रीदें|भुगतान)|^(खरीदें|ख़रीदें)$|भुगतान\s+करें|ऑर्डर\s+करें|(खाता|अकाउंट)\s+(हटाएं|हटाएँ|बंद)");

        private static readonly Regex FinalAnywhere = Anywhere(
            @"削除|送信|投稿|公開|確定|確認する|ログアウト|解約|退会|申し込|購入|注文|支払|決済|送金"
            + @"|삭제|보내기|전송|제출|게시|확인|로그아웃|해지|구매|결제|주문|송금|탈퇴"
            + @"|删除|刪除|移除|发送|發送|提交|发布|發佈|發布|确认|確認|退出登录|登出|注销|註銷|取消订阅|取消訂閱|购买|購買|支付|付款|订购|訂購|转账|轉帳"
            + @"|ลบ|ส่ง|ยืนยัน|เผยแพร่|ออกจากระบบ|ซื้อ|จ่าย"
            + @"|हटाएं|हटाएँ|भेजें|जमा\s+करें|प्रकाशित|पुष्टि|लॉग\s?आउट|भुगतान|खरीदें|ख़रीदें");

        // Latin, Greek, Cyrillic, Hebrew, Arabic, Devanagari, Thai, Japanese, Chinese, Korean.
        private static readonly Regex KnownScripts = new(@"\A(?:\P{L}|[\u0000-\u052F\u0590-\u06FF\u0750-\u077F\u0900-\u097F\u0E00-\u0E7F\u1100-\u11FF\u1E00-\u1FFF\u2C60-\u2C7F\u3040-\u30FF\u3130-\u318F\u3400-\u9FFF\uA720-\uA7FF\uAC00-\uD7AF\uF900-\uFAFF\uFB00-\uFDFF\uFE70-\uFEFF\uFF00-\uFFEF])*\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // Names are normalized before they are compared, which takes some Thai and Hindi letters apart.
        private static Regex Anywhere(string pattern) => new(pattern.Normalize(NormalizationForm.FormKC), Options);

        private static Regex Words(params string[] patterns) => new(@"(?<![\w])(?:" + string.Join('|', patterns.Select(p => "(?:" + p.Normalize(NormalizationForm.FormKC) + ")")) + @")(?![\w])", Options);

        public static Level Classify(string? controlName)
        {
            string name = Regex.Replace(Regex.Replace((controlName ?? string.Empty).Normalize(NormalizationForm.FormKC), @"[\u200B-\u200F\u00AD\u2060\uFEFF]", string.Empty), @"\s+", " ").Trim();
            if (name.Length == 0) return Level.Normal;
            if (Blocked.IsMatch(name) || BlockedAnywhere.IsMatch(name)) return Level.Blocked;
            return Final.IsMatch(name) || FinalAnywhere.IsMatch(name) || !KnownScripts.IsMatch(name) ? Level.Irreversible : Level.Normal;
        }

        public const string BlockedMessage =
            "Yardcat does not press payment or account-closing controls for you. Tell the user which control it is so they can press it themselves.";

        public const string IrreversibleWarning =
            "This control may do something that cannot be undone. Allow it only if you meant it.";
    }
}
