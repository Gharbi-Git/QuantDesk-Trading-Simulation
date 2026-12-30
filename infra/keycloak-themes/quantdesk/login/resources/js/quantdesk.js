// Local, advisory registration checklist. No logging, storage or network calls.
// Keycloak alone enforces the actual password policy and validates the submission.
(() => {
  function enhance() {
    const form = document.getElementById('kc-register-form');
    const password = form?.querySelector('input[name="password"]');
    if (!password || document.getElementById('qd-password-guide')) return;
    const guide = document.createElement('div'); guide.id = 'qd-password-guide'; guide.className = 'qd-password-guide';
    const summary = document.createElement('p'); summary.setAttribute('aria-live','polite'); guide.append(summary);
    const list = document.createElement('ul'); guide.append(list);
    const rules = [['12 or more characters', p => p.length >= 12], ['Uppercase letter', p => /[A-Z]/.test(p)], ['Lowercase letter', p => /[a-z]/.test(p)], ['Number', p => /[0-9]/.test(p)], ['Special character', p => /[^A-Za-z0-9\s]/.test(p)]];
    const rows = rules.map(() => { const row = document.createElement('li'); list.append(row); return row; });
    function update() {
      let count = 0;
      rules.forEach(([label, test], index) => { const met = test(password.value); count += Number(met); rows[index].dataset.met = String(met); rows[index].textContent = `${met ? '✓' : '○'} ${label}`; });
      summary.textContent = `Password checklist · ${count} of ${rules.length} checks met. Server validation applies.`;
    }
    const group = password.closest('.form-group') || password.parentElement;
    group?.after(guide); password.addEventListener('input', update); update();
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', enhance); else enhance();
})();
