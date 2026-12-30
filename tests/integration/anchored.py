"""Checks of the anchored rows of an account's preview (« Because you liked … »), shared by the integration runs."""
from __future__ import annotations

BECAUSE = "Parce que tu as aimé "


def because_rows(name: str, rows: dict) -> list[str]:
    """The « Because » rows of a new installation (one section of three rows since 1.8.0): each around a liked title of
    its own, said in its title."""
    titles = sorted(str(r.get("Title") or "") for k, r in rows.items() if k.startswith("ParceQue"))
    problems = [f"{name} : rangée « Parce que » sans son titre aimé ({t})" for t in titles if not t.startswith(BECAUSE)]
    if len(set(titles)) < len(titles):
        problems.append(f"{name} : deux rangées « Parce que » autour du même titre aimé {titles}")
    return problems


def served(name: str, rows: dict, hss_row) -> list[str]:
    """Each « Because » row of the preview is served by Home Screen Sections too: the preview reads the lists, never the
    method that serves them (1.8.0 and 1.8.1: rows 2 and 3 computed, previewed, and empty on the home screen)."""
    return [f"{name} : rangée « {r.get('Title')} » de l'aperçu, vide à l'accueil (Home Screen Sections, {k})" for k, r in rows.items()
            if k.startswith("ParceQue") and any(not c.get("External") for c in r.get("Cards", [])) and not hss_row("RecoPlus" + k)]


def anchored_section(name: str, rows: dict, row: str) -> tuple[dict, list[str]]:
    """An anchored section of a list of the moment: default title « Because you liked X », never the liked title of a
    « Because » row. Returns what the report shows and the problems."""
    f_row = rows.get(row) or {}
    shown = {"titre": f_row.get("Title"), "titres": [x["Name"] for x in f_row.get("Cards", [])][:8]}
    anchors = {r.get("Title") for k, r in rows.items() if k.startswith("ParceQue")}
    problems = []
    if f_row and not str(f_row.get("Title") or "").startswith(BECAUSE):
        problems.append(f"{name} : section ancrée sur une liste du moment, titre « {f_row.get('Title')} » sans son titre aimé")
    if f_row and f_row.get("Title") in anchors:
        problems.append(f"{name} : section ancrée et rangée « Parce que » autour du même titre aimé ({f_row.get('Title')})")
    return shown, problems
