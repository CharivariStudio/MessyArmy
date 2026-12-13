// The site's own additions to DocFX's modern template, which loads this module and calls its `start` first thing on
// every page (Docs/CSharpRules.md X8).

// The repo on Forgejo, where a remark's "#N" and "decision N" lead. Here rather than in docfx.json's globalMetadata,
// which the modern template doesn't hand to the page.
const repo = 'https://forgejo.nchomelab.ovh/ncadmin/Messy'
const architecture = `${repo}/src/branch/master/Docs/Architecture.md`

function start() {
  linkRemarks()
  foldRemarks()
}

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

// In the remarks' prose, "#N" links to Forgejo's issue N (which redirects to the pull request when N is one), and
// "decision N" to that decision in Docs/Architecture.md, where Loum/Tools/DecisionAnchors gives each its anchor
// (Forgejo prefixes the id with "user-content-"). In "decisions N and M", "N, M and K" or "N to M", each number links
// to its own. Code, and what's already a link, stay as they are.
const number = String.raw`\d+(?: to \d+)?`
const reference = new RegExp(
  String.raw`(?<![\w&])#(\d+)\b|\b(decisions?) (${number}(?:(?:, ${number})*,? and ${number})?)\b`,
  'g',
)

function linkRemarks() {
  for (const remarks of document.querySelectorAll('article div.markdown.remarks')) {
    const walker = document.createTreeWalker(remarks, NodeFilter.SHOW_TEXT, {
      acceptNode: node =>
        node.parentElement.closest('code, pre, a') === null ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT,
    })
    const texts = []
    while (walker.nextNode()) texts.push(walker.currentNode)
    for (const text of texts) linkText(text)
  }
}

function linkText(text) {
  const value = text.nodeValue
  const parts = []
  let last = 0
  for (const match of value.matchAll(reference)) {
    parts.push(value.slice(last, match.index))
    if (match[1] !== undefined) {
      parts.push(link(`${repo}/issues/${match[1]}`, match[0]))
    } else if (match[2] === 'decision') {
      parts.push(link(decision(match[3]), match[0]))
    } else {
      parts.push(`${match[2]} `)
      for (const piece of match[3].split(/(\d+)/)) {
        if (/^\d+$/.test(piece)) parts.push(link(decision(piece), piece))
        else if (piece !== '') parts.push(piece)
      }
    }
    last = match.index + match[0].length
  }
  if (last === 0) return
  parts.push(value.slice(last))
  text.replaceWith(...parts.filter(part => part !== ''))
}

function decision(number) {
  return `${architecture}#user-content-decision-${number}`
}

function link(href, label) {
  const a = document.createElement('a')
  a.href = href
  a.textContent = label
  return a
}

export default {
  start,
  // Mermaid names each diagram's SVG after the clock unless its ids are deterministic: two diagrams drawn in the same
  // millisecond then share one, and the second is drawn into the first's (seen with three on a page).
  mermaid: { deterministicIds: true },
}
