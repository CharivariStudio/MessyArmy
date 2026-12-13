// The site's own additions to DocFX's modern template, which loads this module and calls its `start` first thing on
// every page (Docs/CSharpRules.md X8).

// Each remarks section of an API page, a type's (an h2) or a member's (an h4), then its text, folded under a closed
// "Remarks": the maintainers' detail stays a click away without crowding the integrator's page. The heading goes, so
// "In this article" doesn't list it; its id moves to the fold, which a link to it opens.
function foldRemarks() {
  for (const text of document.querySelectorAll('article div.markdown.remarks')) {
    const heading = text.previousElementSibling
    const titled = heading !== null && heading.id.endsWith('_remarks')
    const fold = document.createElement('details')
    fold.className = 'remarks-fold'
    const summary = document.createElement('summary')
    summary.textContent = titled ? heading.textContent.trim() : 'Remarks'
    fold.append(summary)
    if (titled) {
      fold.id = heading.id
      heading.remove()
    }
    text.replaceWith(fold)
    fold.append(text)
  }
  openLinked()
  window.addEventListener('hashchange', openLinked)
}

// A link to a remarks section opens its fold.
function openLinked() {
  const id = decodeURIComponent(window.location.hash.slice(1))
  const fold = id ? document.getElementById(id) : null
  if (fold instanceof HTMLDetailsElement && fold.classList.contains('remarks-fold')) fold.open = true
}

export default {
  start: foldRemarks,
  // Mermaid names each diagram's SVG after the clock unless its ids are deterministic: two diagrams drawn in the same
  // millisecond then share one, and the second is drawn into the first's (seen with three on a page).
  mermaid: { deterministicIds: true },
}
