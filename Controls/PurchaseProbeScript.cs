namespace Horizon.Stealth.Controls;

internal static class PurchaseProbeScript
{
    private const string Common = """
var MONEY = /\d[\d.,\u00a0 ]*\s?(?:€|\$|£|EUR|USD|GBP|BGN|RON|CHF|PLN|CZK|лв|lei|zł|Kč|Ft|₺|¥|kr\.?|SEK|NOK|DKK|HUF|TRY|JPY|CAD|AUD)|(?:€|\$|£|EUR|USD|GBP|BGN|RON|CHF|PLN|CZK|лв|lei|zł|Kč|Ft|₺|¥|SEK|NOK|DKK|HUF|TRY|JPY|CAD|AUD)\s?\d/i;
var TOTAL_HI = /(grand\s*total|order\s*total|total\s*(paid|amount|due|charged|payable)|amount\s*(paid|charged|due)|you\s*paid|обща\s*сума|платена\s*сума|сума\s*за\s*плащане|за\s*плащане|gesamtbetrag|gesamtsumme|endsumme|zu\s*zahlen|bezahlter\s*betrag|total\s*(à|a)\s*payer|montant\s*total|montant\s*pay(é|e)|importe\s*total|total\s*a\s*pagar|importo\s*totale|totale\s*(ordine|da\s*pagare)|total\s*de\s*plat(ă|a)|toplam\s*tutar|(ö|o)denecek|do\s*zap(ł|l)aty|razem\s*do\s*zap(ł|l)aty|totaalbedrag|te\s*betalen)/i;
var TOTAL_LO = /(^|[^a-z])total(?![a-z])|общо|gesamt|summe|totale?(?![a-z])|toplam|razem|totaal/i;
var TOTAL_NO = /(sub\s*-?\s*total|tax|vat|shipping|delivery|discount|saving|points|ддс|доставка|отстъпка|междинна|mwst|steuer|versand|rabatt|zwischensumme|tva|livraison|remise|sous-total|iva|env(í|i)o|spedizione|sconto|kdv|kargo|ara\s*toplam|podatek|dostawa|rabat|btw|verzend|korting)/i;

function clean(s) { return String(s || '').replace(/\s+/g, ' ').trim(); }

function findTotal() {
    var best = null, bestPri = 0;
    var els = document.querySelectorAll('tr, li, div, p, dt, span, td, th, h2, h3, h4');
    for (var i = 0; i < els.length; i++) {
        var el = els[i];
        if (el.children.length > 4) continue;
        var own = clean(el.innerText);
        if (!own || own.length > 100) continue;
        var pri = 0;
        if (TOTAL_HI.test(own) && !/sub\s*-?\s*total/i.test(own)) pri = 3;
        else if (TOTAL_LO.test(own) && !TOTAL_NO.test(own)) pri = 1;
        if (!pri) continue;
        var text = own;
        if (!/\d/.test(text)) {
            var sib = el.nextElementSibling;
            if (sib) text = own + ' ' + clean(sib.innerText);
        }
        if (!/\d/.test(text) || text.length > 160) continue;
        if (!MONEY.test(text) && !/\d[.,]\d{2}\b/.test(text)) continue;
        if (pri >= bestPri) { best = text; bestPri = pri; }
    }
    return best;
}

function currencyHint() {
    var m = document.querySelector('meta[itemprop="priceCurrency"], meta[property="og:price:currency"], meta[property="product:price:currency"]');
    return m && m.content ? String(m.content).toUpperCase() : '';
}
""";

    private const string OrderBody = """
var CONFIRM = /(thank you for (your )?(order|purchase|payment)|order (is )?(confirmed|complete|received|placed)|payment (was )?(successful|received|complete)|purchase (complete|confirmed)|your order has been|order confirmation|booking confirmed|благодарим (ви )?за (поръчка|покупка|плащане)|поръчката (ви )?е (приета|потвърдена)|плащането е (успешно|прието)|успешно плащане|vielen dank f(ü|u)r (ihre|ihren|deine|deinen) (bestellung|einkauf)|bestellung (best(ä|a)tigt|abgeschlossen|eingegangen)|zahlung (erfolgreich|erhalten|abgeschlossen)|merci pour votre (commande|achat)|commande (confirm(é|e)e|valid(é|e)e|enregistr(é|e)e)|paiement (r(é|e)ussi|accept(é|e)|effectu(é|e))|gracias por tu (pedido|compra)|pedido (confirmado|realizado|recibido)|pago (completado|realizado|exitoso)|grazie per (il tuo )?(ordine|acquisto)|ordine (confermato|completato|ricevuto)|pagamento (riuscito|completato|effettuato)|mul(ț|t)umim pentru comand(ă|a)|comanda (a fost )?(plasat(ă|a)|confirmat(ă|a))|plat(ă|a) reu(ș|s)it(ă|a)|sipari(ş|s)iniz (al(ı|i)nd(ı|i)|onayland(ı|i))|(ö|o)deme ba(ş|s)ar(ı|i)l(ı|i)|dzi(ę|e)kujemy za (zam(ó|o)wienie|zakup)|zam(ó|o)wienie (przyj(ę|e)te|potwierdzone)|p(ł|l)atno(ś|s)(ć|c) zako(ń|n)czona|bedankt voor (je|uw) bestelling|bestelling (bevestigd|ontvangen)|betaling geslaagd)/i;

function ldObjects() {
    var out = [];
    var nodes = document.querySelectorAll('script[type="application/ld+json"]');
    function walk(o) {
        if (!o) return;
        if (Array.isArray(o)) { o.forEach(walk); return; }
        if (typeof o !== 'object') return;
        out.push(o);
        if (o['@graph']) walk(o['@graph']);
    }
    for (var i = 0; i < nodes.length; i++) {
        try { walk(JSON.parse(nodes[i].textContent)); } catch (e) {}
    }
    return out;
}

var title = document.title || '';
var body = document.body ? (document.body.innerText || '') : '';
var head = body.slice(0, 8000);
var score = 0;
if (CONFIRM.test(head)) score += 2;
if (CONFIRM.test(title)) score += 1;
if (/(confirm|thank|success|receipt|complete|paid|order-status|orderstatus|invoice)/i.test(location.pathname)) score += 1;

var orderRef = '', ldTotal = '', ldCurrency = '', ldDate = '', ldSeller = '', ldOrder = false;
var objs = ldObjects();
for (var a = 0; a < objs.length; a++) {
    var o = objs[a];
    var t = o['@type'];
    var ts = Array.isArray(t) ? t.join(' ') : String(t || '');
    if (!/(^|\s)(Order|Invoice)(\s|$)/.test(ts)) continue;
    ldOrder = true;
    orderRef = String(o.orderNumber || o.confirmationNumber || orderRef || '');
    var due = o.totalPaymentDue || o.totalPrice || o.price;
    if (due && typeof due === 'object') {
        ldTotal = String(due.price || due.value || '');
        ldCurrency = String(due.priceCurrency || '');
    } else if (due) {
        ldTotal = String(due);
        ldCurrency = String(o.priceCurrency || '');
    }
    ldDate = String(o.orderDate || o.paymentDue || '');
    var seller = o.seller || o.merchant || o.provider;
    if (seller) ldSeller = String(seller.name || seller);
}

if (!orderRef) {
    var re = /(?:order|поръчка|confirmation|booking|reference|invoice|номер|bestellnummer|auftragsnummer|bestellung|num(é|e)ro de commande|commande|n(ú|u)mero de pedido|pedido|numero (d')?ordine|ordine|num(ă|a)rul comenzii|comanda|sipari(ş|s) (no|numaras(ı|i))|numer zam(ó|o)wienia|zam(ó|o)wienie|bestelnummer|ordernummer)[^A-Za-z0-9\n]{0,20}(?:no\.?|number|#|№|id|ref\.?|nr\.?)?[^A-Za-z0-9\n]{0,6}([A-Za-z0-9][A-Za-z0-9\-_\/]{4,24})/ig;
    var m;
    while (!orderRef && (m = re.exec(head)) !== null) {
        var candidate = m[m.length - 1];
        if (candidate && /\d/.test(candidate)) orderRef = candidate;
    }
}

var totalText = findTotal();
if (!totalText && ldTotal) totalText = ldTotal + ' ' + ldCurrency;

var lines = [];
var bestTable = null, bestMoney = 0;
var tables = document.querySelectorAll('table');
for (var ti = 0; ti < tables.length; ti++) {
    var tb = tables[ti];
    if (tb.offsetParent === null) continue;
    var rows = tb.querySelectorAll('tr');
    if (rows.length < 2) continue;
    var money = 0;
    for (var r = 0; r < rows.length; r++) {
        if (MONEY.test(rows[r].innerText || '')) money++;
    }
    if (money > bestMoney) { bestMoney = money; bestTable = tb; }
}
if (bestTable) {
    var trs = bestTable.querySelectorAll('tr');
    for (var k = 0; k < trs.length && lines.length < 40; k++) {
        var cells = trs[k].querySelectorAll('th, td');
        var parts = [];
        for (var c = 0; c < cells.length; c++) {
            var ct = clean(cells[c].innerText);
            if (ct) parts.push(ct);
        }
        if (parts.length) lines.push(parts.join(' | ').slice(0, 200));
    }
} else {
    var items = document.querySelectorAll('[class*="line-item"],[class*="order-item"],[class*="cart-item"],[class*="item-row"],[class*="product-row"]');
    var seen = {};
    for (var q = 0; q < items.length && lines.length < 40; q++) {
        var tx = clean(items[q].innerText).slice(0, 200);
        if (tx && !seen[tx]) { seen[tx] = true; lines.push(tx); }
    }
}

if (orderRef) score += 1;
if (ldOrder) score += 2;
if (totalText) score += 1;

var og = document.querySelector('meta[property="og:site_name"]');
var merchant = ldSeller || (og && og.content) || '';

return {
    isOrder: !!totalText && score >= 3,
    score: score,
    merchant: String(merchant).slice(0, 80),
    totalText: totalText || '',
    currencyHint: ldCurrency || currencyHint(),
    orderRef: String(orderRef).slice(0, 60),
    date: ldDate,
    lines: lines
};
""";

    private const string TotalBody = """
var text = findTotal();
if (!text) return null;
return { totalText: text, currencyHint: currencyHint() };
""";

    public static readonly string Order = "(function(){try{" + Common + OrderBody + "}catch(e){return null;}})()";

    public static readonly string Total = "(function(){try{" + Common + TotalBody + "}catch(e){return null;}})()";
}