// Shared UI behaviour: language switch persisted in a cookie.
document.addEventListener('click', function (event) {
  var button = event.target.closest('[data-lang]');
  if (!button) return;
  event.preventDefault();
  var lang = button.getAttribute('data-lang');
  if (lang !== 'uk' && lang !== 'en') return;
  var secure = location.protocol === 'https:' ? ';secure' : '';
  document.cookie = 'insait_lang=' + lang + ';path=/;max-age=31536000;samesite=lax' + secure;
  location.reload();
});

document.addEventListener('click', function (event) {
  var toggle = event.target.closest('[data-toggle-password]');
  if (!toggle) return;
  var input = document.getElementById(toggle.getAttribute('data-toggle-password'));
  if (!input) return;
  event.preventDefault();
  var visible = input.type === 'password';
  input.type = visible ? 'text' : 'password';
  var label = visible ? toggle.dataset.hideLabel : toggle.dataset.showLabel;
  if (label) {
    toggle.setAttribute('aria-label', label);
    toggle.setAttribute('title', label);
  }
  toggle.classList.toggle('is-on', visible);
});
