using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.Data.Json;
using Klyra_Remastered.Models;

namespace Klyra_Remastered.Services
{
    public sealed class AutofillService
    {
        public static AutofillService Instance { get; } = new AutofillService();

        private const string AutofillFile = "autofill_entries.json";
        private bool _isInitialized;

        public ObservableCollection<AutofillEntry> Entries { get; } = new ObservableCollection<AutofillEntry>();

        public event EventHandler AutofillChanged;

        private AutofillService() { }

        public async Task InitializeAsync()
        {
            if (_isInitialized) return;
            _isInitialized = true;

            JsonArray arr = await StorageService.ReadJsonArrayAsync(AutofillFile);
            if (arr != null)
            {
                foreach (IJsonValue v in arr)
                {
                    if (v.ValueType == JsonValueType.Object)
                    {
                        var entry = AutofillEntry.FromJson(v.GetObject());
                        if (entry.HasAnyValue)
                        {
                            Entries.Add(entry);
                        }
                    }
                }
            }
        }

        public bool ContainsEquivalent(AutofillEntry candidate)
        {
            if (candidate == null || !candidate.HasAnyValue) return true;
            string key = candidate.GetDedupeKey();
            return Entries.Any(e => e.GetDedupeKey() == key);
        }

        public async Task AddOrMergeEntryAsync(AutofillEntry entry)
        {
            if (entry == null || !entry.HasAnyValue) return;
            if (ContainsEquivalent(entry)) return;

            // If an existing entry shares the same email or name and only fills missing fields, update it; otherwise insert new
            AutofillEntry partialMatch = null;
            if (!string.IsNullOrWhiteSpace(entry.Email))
            {
                partialMatch = Entries.FirstOrDefault(e =>
                    string.Equals(e.Email, entry.Email.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (partialMatch != null)
            {
                if (!string.IsNullOrWhiteSpace(entry.Name)) partialMatch.Name = entry.Name.Trim();
                if (!string.IsNullOrWhiteSpace(entry.Phone)) partialMatch.Phone = entry.Phone.Trim();
                if (!string.IsNullOrWhiteSpace(entry.Address)) partialMatch.Address = entry.Address.Trim();
                if (!string.IsNullOrWhiteSpace(entry.PostalCode)) partialMatch.PostalCode = entry.PostalCode.Trim();
                int idx = Entries.IndexOf(partialMatch);
                if (idx >= 0)
                {
                    Entries.RemoveAt(idx);
                    Entries.Insert(0, partialMatch);
                }
            }
            else
            {
                Entries.Insert(0, entry);
            }

            while (Entries.Count > 100)
            {
                Entries.RemoveAt(Entries.Count - 1);
            }

            await SaveAsync();
        }

        public async Task RemoveEntryAsync(AutofillEntry entry)
        {
            if (entry == null) return;
            Entries.Remove(entry);
            await SaveAsync();
        }

        public async Task ClearAllAsync()
        {
            Entries.Clear();
            await SaveAsync();
        }

        public async Task SaveAsync()
        {
            var arr = ToJsonArray();
            await StorageService.WriteJsonAsync(AutofillFile, arr);
            AutofillChanged?.Invoke(this, EventArgs.Empty);
        }

        public JsonArray ToJsonArray()
        {
            var arr = new JsonArray();
            foreach (var e in Entries)
            {
                if (e.HasAnyValue)
                {
                    arr.Add(e.ToJson());
                }
            }
            return arr;
        }

        public string BuildPushProfilesScript()
        {
            bool enabled = BrowserDataService.Instance.Settings.EnableFormAutofill;
            string json = enabled ? ToJsonArray().Stringify() : "[]";
            string flag = enabled ? "true" : "false";
            return $"if(window.__klyraSetAutofillState) window.__klyraSetAutofillState({json}, {flag});";
        }

        /// <summary>
        /// Injected via CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync.
        /// Suggests/fills non-sensitive fields (name, email, tel, address, postal_code) and captures form submissions safely.
        /// Never inspects passwords, credit cards, or secret tokens.
        /// </summary>
        public string BuildDocumentCreatedScript()
        {
            string initialJson = BrowserDataService.Instance.Settings.EnableFormAutofill
                ? ToJsonArray().Stringify()
                : "[]";
            string initialEnabled = BrowserDataService.Instance.Settings.EnableFormAutofill ? "true" : "false";

            return @"
(function() {
    if (window.__klyraAutofillInstalled) return;
    window.__klyraAutofillInstalled = true;

    var profiles = " + initialJson + @";
    var isEnabled = " + initialEnabled + @";
    var popupEl = null;
    var activeInput = null;

    window.__klyraSetAutofillState = function(newProfiles, enabledFlag) {
        profiles = Array.isArray(newProfiles) ? newProfiles : [];
        isEnabled = !!enabledFlag;
        if (!isEnabled) hidePopup();
    };

    var sensitiveRe = /pass|pwd|senha|card|cartao|cc-|cvv|cvc|csc|expir|pan|ssn|cpf|rg|pin|otp|token|secret|auth/i;

    function classifyInput(el) {
        if (!el || el.tagName !== 'INPUT') return null;
        if (el.readOnly || el.disabled) return null;
        var t = (el.type || 'text').toLowerCase();
        if (t === 'password' || t === 'hidden' || t === 'submit' || t === 'button' || t === 'checkbox' || t === 'radio' || t === 'file' || t === 'range' || t === 'color')
            return null;

        var ac = (el.getAttribute('autocomplete') || '').toLowerCase();
        if (ac === 'off' || ac === 'new-password' || ac === 'current-password' || ac.indexOf('cc-') === 0)
            return null;

        var sig = ((el.name || '') + ' ' + (el.id || '') + ' ' + (el.placeholder || '') + ' ' + ac + ' ' + (el.getAttribute('aria-label') || '')).toLowerCase();
        if (sensitiveRe.test(sig)) return null;

        if (t === 'email' || ac.indexOf('email') >= 0 || /\b(e-?mail|correo)\b/.test(sig)) return 'email';
        if (t === 'tel' || ac.indexOf('tel') >= 0 || /\b(phone|telefone|teléfono|telefono|celular|movil|móvil|whatsapp|fone|mobile|tel)\b/.test(sig)) return 'phone';
        if (ac === 'postal-code' || /\b(cep|zip|postal|postcode|codigo.?postal|código.?postal)\b/.test(sig)) return 'postal_code';
        if (ac.indexOf('address') >= 0 || ac.indexOf('street') >= 0 || /\b(address|endereco|endereço|direccion|dirección|calle|logradouro|rua|street)\b/.test(sig)) return 'address';
        if (ac === 'name' || ac === 'given-name' || ac === 'family-name' || /\b(full.?name|nome.?completo|nombre.?completo|nome|nombre|name)\b/.test(sig)) return 'name';
        return null;
    }

    function setNativeValue(input, val) {
        if (!input || val == null) return;
        var setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value');
        if (setter && setter.set) {
            setter.set.call(input, val);
        } else {
            input.value = val;
        }
        input.dispatchEvent(new Event('input', { bubbles: true }));
        input.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function hidePopup() {
        if (popupEl && popupEl.parentNode) {
            popupEl.parentNode.removeChild(popupEl);
        }
        popupEl = null;
        activeInput = null;
    }

    function fillProfileFromInput(targetInput, prof) {
        var kind = classifyInput(targetInput);
        if (kind && prof[kind]) {
            setNativeValue(targetInput, prof[kind]);
        }
        var form = targetInput.form || targetInput.closest('form');
        if (form) {
            var inputs = form.querySelectorAll('input');
            for (var i = 0; i < inputs.length; i++) {
                var inp = inputs[i];
                if (inp === targetInput || (inp.value && inp.value.trim().length > 0)) continue;
                var k = classifyInput(inp);
                if (k && prof[k]) {
                    setNativeValue(inp, prof[k]);
                }
            }
        }
        hidePopup();
    }

    function showPopupFor(input) {
        if (!isEnabled || !profiles || profiles.length === 0) return;
        var kind = classifyInput(input);
        if (!kind) { hidePopup(); return; }

        var typed = (input.value || '').trim().toLowerCase();
        var matches = [];
        for (var i = 0; i < profiles.length; i++) {
            var p = profiles[i];
            var v = p[kind];
            if (!v) continue;
            if (typed.length === 0 || v.toLowerCase().indexOf(typed) === 0) {
                matches.push(p);
            }
        }
        if (matches.length === 0) { hidePopup(); return; }

        hidePopup();
        activeInput = input;

        var rect = input.getBoundingClientRect();
        var dark = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;

        popupEl = document.createElement('div');
        popupEl.style.cssText = [
            'position:fixed',
            'left:' + Math.max(4, rect.left) + 'px',
            'top:' + (rect.bottom + 1) + 'px',
            'min-width:' + Math.max(210, Math.min(360, rect.width)) + 'px',
            'max-width:380px',
            'background:' + (dark ? '#2B2B2B' : '#F9F9F9'),
            'color:' + (dark ? '#FFFFFF' : '#1F1F1F'),
            'border:1px solid #0078D7',
            'box-shadow:0 4px 12px rgba(0,0,0,0.28)',
            'z-index:2147483646',
            'font-family:""Segoe UI"",sans-serif',
            'font-size:12.5px',
            'padding:2px 0'
        ].join(';');

        matches.slice(0, 4).forEach(function(prof) {
            var row = document.createElement('div');
            row.style.cssText = 'padding:6px 12px;cursor:pointer;display:flex;flex-direction:column;gap:1px;';
            row.onmouseenter = function() { row.style.background = dark ? '#3D3D3D' : '#E5F1FB'; };
            row.onmouseleave = function() { row.style.background = 'transparent'; };

            var mainTxt = document.createElement('div');
            mainTxt.style.cssText = 'font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
            mainTxt.textContent = prof[kind];

            var subParts = [];
            ['name', 'email', 'phone', 'address', 'postal_code'].forEach(function(k) {
                if (k !== kind && prof[k]) subParts.push(prof[k]);
            });

            row.appendChild(mainTxt);
            if (subParts.length > 0) {
                var subTxt = document.createElement('div');
                subTxt.style.cssText = 'font-size:11px;opacity:0.75;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
                subTxt.textContent = subParts.join(' • ');
                row.appendChild(subTxt);
            }

            row.addEventListener('mousedown', function(ev) {
                ev.preventDefault();
                ev.stopPropagation();
                fillProfileFromInput(input, prof);
            });
            popupEl.appendChild(row);
        });

        (document.body || document.documentElement).appendChild(popupEl);
    }

    document.addEventListener('focusin', function(e) {
        if (e.target && e.target.tagName === 'INPUT') showPopupFor(e.target);
    }, true);

    document.addEventListener('input', function(e) {
        if (e.target && e.target === activeInput) showPopupFor(e.target);
    }, true);

    document.addEventListener('mousedown', function(e) {
        if (popupEl && !popupEl.contains(e.target) && e.target !== activeInput) hidePopup();
    }, true);

    window.addEventListener('scroll', hidePopup, true);
    window.addEventListener('resize', hidePopup, true);

    function captureContainerFields(root) {
        if (!isEnabled || !root || !window.chrome || !window.chrome.webview) return;
        var inputs = root.querySelectorAll('input');
        var captured = {};
        var count = 0;
        for (var i = 0; i < inputs.length; i++) {
            var inp = inputs[i];
            var val = (inp.value || '').trim();
            if (!val || val.length > 180) continue;
            var k = classifyInput(inp);
            if (k && !captured[k]) {
                captured[k] = val;
                count++;
            }
        }
        if (count > 0) {
            try {
                window.chrome.webview.postMessage(JSON.stringify({
                    type: 'klyra_autofill_captured',
                    entry: captured
                }));
            } catch (err) {}
        }
    }

    document.addEventListener('submit', function(e) {
        if (e.target) captureContainerFields(e.target);
    }, true);
})();";
        }
    }
}

