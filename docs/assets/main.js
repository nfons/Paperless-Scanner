(() => {
  // Highlight the docs section currently on screen.
  const navLinks = Array.from(document.querySelectorAll('.docs-nav a'));
  const sections = navLinks
    .map(a => document.querySelector(a.getAttribute('href')))
    .filter(Boolean);

  const setActive = (id) => {
    navLinks.forEach(a => a.classList.toggle('active', a.getAttribute('href') === `#${id}`));
  };

  const observer = new IntersectionObserver((entries) => {
    entries.forEach(entry => {
      if (entry.isIntersecting) setActive(entry.target.id);
    });
  }, { rootMargin: '-30% 0px -60% 0px', threshold: 0 });

  sections.forEach(section => observer.observe(section));

  /* Point the download buttons straight at the latest release's files.
     If GitHub can't be reached they keep linking to the releases page. */
  const note = document.getElementById('release-note');
  fetch('https://api.github.com/repos/nfons/Paperless-Scanner/releases/latest')
    .then(response => (response.ok ? response.json() : Promise.reject(response.status)))
    .then(release => {
      const assets = release.assets || [];
      const find = (part) => assets.find(a => a.name.includes(part));

      document.querySelectorAll('[data-asset]').forEach(button => {
        const asset = find(button.dataset.asset);
        if (asset) button.href = asset.browser_download_url;
        else if (button.dataset.asset === 'macos-arm64') button.title = 'No Apple silicon build in this release; opens the releases page.';
      });

      const isMac = /Mac/i.test(navigator.platform || navigator.userAgent);
      const mine = isMac ? find('macos-arm64') || find('macos-x64') : find('windows');
      const main = document.getElementById('download-btn');
      if (mine) {
        main.href = mine.browser_download_url;
        main.textContent = isMac ? 'Download for macOS' : 'Download for Windows';
      }

      if (note && release.tag_name) {
        const date = release.published_at ? new Date(release.published_at).toLocaleDateString() : '';
        note.textContent = `Latest release: ${release.tag_name}${date ? ` · ${date}` : ''}`;
      }
    })
    .catch(() => { /* keep the static links */ });
})();
