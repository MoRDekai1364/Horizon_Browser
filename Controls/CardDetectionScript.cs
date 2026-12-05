namespace Horizon.Stealth.Controls;

internal static class CardDetectionScript
{
    public const string Source = """
(function () {
    'use strict';
    if (window.__hzCardWired) return;
    window.__hzCardWired = true;

    var AUTOCOMPLETE = {
        'cc-number': 'number',
        'cc-name': 'name',
        'cc-exp': 'exp',
        'cc-exp-month': 'expMonth',
        'cc-exp-year': 'expYear',
        'cc-csc': 'cvv'
    };

    var HINTS = [
        ['cvv', /(cvv|cvc|csc|security.?code|card.?code|verification.?code|cid\b)/i],
        ['number', /(card.?(number|num|no)\b|cc.?(num|number|no)\b|cardnumber|credit.?card.?(number|num)|\bpan\b)/i],
        ['expMonth', /(exp(iry|iration)?.?month|month.?exp|card.?month|cc.?month|\bmm\b)/i],
        ['expYear', /(exp(iry|iration)?.?year|year.?exp|card.?year|cc.?year|\byy(yy)?\b)/i],
        ['exp', /(exp(iry|iration)?(.?date)?|valid.?(thru|until|through)|\bmm ?\/ ?yy)/i],
        ['name', /(name.?on.?card|card.?holder|cardholder|holder.?name|cc.?name)/i]
    ];

    var SKIP_TYPES = ['hidden', 'checkbox', 'radio', 'submit', 'button', 'file', 'image', 'reset', 'range', 'color'];

    function roleOf(el) {
        if (!el || (el.tagName !== 'INPUT' && el.tagName !== 'SELECT')) return null;
        if (el.tagName === 'INPUT') {
            var t = (el.type || 'text').toLowerCase();
            if (SKIP_TYPES.indexOf(t) !== -1) return null;
        }
        var ac = (el.getAttribute('autocomplete') || '').toLowerCase().split(/\s+/);
        for (var i = 0; i < ac.length; i++) {
            if (AUTOCOMPLETE[ac[i]]) return AUTOCOMPLETE[ac[i]];
        }
        var text = [el.name, el.id, el.placeholder, el.getAttribute('aria-label'), el.getAttribute('data-elements-stable-field-name')].join(' ');
        if (!text.trim()) return null;
        for (var j = 0; j < HINTS.length; j++) {
            if (HINTS[j][1].test(text)) return HINTS[j][0];
        }
        return null;
    }

    function visible(el) {
        if (!el.isConnected || el.disabled || el.readOnly) return false;
        var r = el.getBoundingClientRect();
        if (r.width < 4 || r.height < 4) return false;
        var cs = window.getComputedStyle(el);
        if (cs.visibility === 'hidden' || cs.display === 'none' || parseFloat(cs.opacity) === 0) return false;
        return true;
    }

    function scan() {
        var map = {};
        var els = document.querySelectorAll('input, select');
        for (var i = 0; i < els.length; i++) {
            var el = els[i];
            var role = roleOf(el);
            if (role && !map[role] && visible(el)) map[role] = el;
        }
        return map;
    }

    function post(o) {
        try { window.chrome.webview.postMessage(o); } catch (e) {}
    }

    var lastSig = '';
    var reportTimer = null;

    function report() {
        var roles = Object.keys(scan()).sort();
        var sig = roles.join(',');
        if (sig === lastSig) return;
        lastSig = sig;
        post({ type: 'card_fields', roles: roles });
    }

    function scheduleReport() {
        clearTimeout(reportTimer);
        reportTimer = setTimeout(report, 400);
    }

    function digits(s) { return String(s || '').replace(/\D/g, ''); }

    function luhn(n) {
        var sum = 0, dbl = false;
        for (var i = n.length - 1; i >= 0; i--) {
            var d = n.charCodeAt(i) - 48;
            if (dbl) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
            dbl = !dbl;
        }
        return sum % 10 === 0;
    }

    var capTimer = null;

    function capture() {
        var m = scan();
        var o = { type: 'card_capture' };
        var any = false;
        if (m.number) {
            var d = digits(m.number.value);
            if (d.length >= 12 && d.length <= 19 && luhn(d)) { o.number = d; any = true; }
        }
        if (m.exp && m.exp.value) { o.exp = String(m.exp.value).trim(); any = true; }
        if (m.expMonth && m.expMonth.value) { o.expMonth = String(m.expMonth.value); any = true; }
        if (m.expYear && m.expYear.value) { o.expYear = String(m.expYear.value); any = true; }
        if (m.cvv && m.cvv.value) {
            var c = digits(m.cvv.value);
            if (c.length >= 3 && c.length <= 4) { o.cvv = c; any = true; }
        }
        if (m.name && m.name.value) { o.name = String(m.name.value).trim().slice(0, 60); any = true; }
        if (any) post(o);
    }

    function scheduleCapture() {
        clearTimeout(capTimer);
        capTimer = setTimeout(capture, 900);
    }

    document.addEventListener('input', function (e) { if (roleOf(e.target)) scheduleCapture(); }, true);
    document.addEventListener('change', function (e) { if (roleOf(e.target)) scheduleCapture(); }, true);
    document.addEventListener('focusin', function (e) { if (roleOf(e.target)) scheduleReport(); }, true);
    document.addEventListener('submit', function () { capture(); }, true);

    function setValue(el, value) {
        var proto = el.tagName === 'SELECT' ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
        var desc = Object.getOwnPropertyDescriptor(proto, 'value');
        el.focus();
        if (desc && desc.set) desc.set.call(el, value); else el.value = value;
        el.dispatchEvent(new Event('input', { bubbles: true }));
        el.dispatchEvent(new Event('change', { bubbles: true }));
        el.blur();
    }

    function setSelect(el, candidates) {
        var wanted = candidates.map(function (c) { return String(c).toLowerCase(); });
        for (var i = 0; i < el.options.length; i++) {
            var o = el.options[i];
            if (wanted.indexOf(String(o.value).toLowerCase()) !== -1 || wanted.indexOf(String(o.text).trim().toLowerCase()) !== -1) {
                setValue(el, o.value);
                return true;
            }
        }
        return false;
    }

    function fill(data) {
        var m = scan();
        var count = 0;

        function put(role, value) {
            var el = m[role];
            if (!el || el.tagName === 'SELECT' || value === undefined || value === null || value === '') return;
            setValue(el, String(value));
            count++;
        }

        put('number', data.number);
        put('name', data.name);
        put('cvv', data.cvv);

        if (m.exp && data.month) {
            var ph = String(m.exp.placeholder || '').toLowerCase();
            var v;
            if (m.exp.maxLength === 4) v = data.month + data.year2;
            else if (/yyyy/.test(ph)) v = data.month + '/' + data.year4;
            else v = data.month + '/' + data.year2;
            setValue(m.exp, v);
            count++;
        }

        if (m.expMonth && data.month) {
            if (m.expMonth.tagName === 'SELECT') {
                if (setSelect(m.expMonth, [data.month, String(parseInt(data.month, 10))])) count++;
            } else {
                put('expMonth', m.expMonth.maxLength === 1 ? String(parseInt(data.month, 10)) : data.month);
            }
        }

        if (m.expYear && data.year4) {
            if (m.expYear.tagName === 'SELECT') {
                if (setSelect(m.expYear, [data.year4, data.year2])) count++;
            } else {
                put('expYear', m.expYear.maxLength === 2 ? data.year2 : data.year4);
            }
        }

        return count;
    }

    Object.defineProperty(window, '__hzFillCard', { value: fill, enumerable: false, configurable: false, writable: false });

    function startObserver() {
        try {
            new MutationObserver(scheduleReport).observe(document.documentElement, { childList: true, subtree: true });
        } catch (e) {}
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', function () { scheduleReport(); startObserver(); });
    } else {
        scheduleReport();
        startObserver();
    }
})();
""";
}