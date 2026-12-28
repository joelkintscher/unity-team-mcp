# unity-mcp

Ein MCP-Server für Unity 6, mit dem mehrere KI-Agents gleichzeitig an einem Projekt arbeiten können, ohne sich zu überschreiben, und mit dem sie ihre Arbeit im laufenden Spiel selbst testen.

- **Agent-Team:** Task-Board mit Abhängigkeiten, Rollen und Übergaben. Die Analyse zeigt, was parallel laufen kann, wie viele Agents sich lohnen und wo Aufgaben kollidieren.
- **Sperren bis in die Szene:** Zwei Agents können an derselben Szene arbeiten, einer an `Main.unity#Level`, einer an `Main.unity#Player`.
- **Augen:** Screenshots von Spiel und Scene View, dazu eine Vier-Seiten-Ansicht einzelner Objekte.
- **Playtests:** Play Mode mit simulierten Eingaben, Prüfungen auf Spielwerte, Zufallseingaben („monkey“), Konsolenfehlern, FPS und Screenshots.
- **Live-Dashboard:** Agents, Aufgaben, Sperren, Playtest-Bilder und Verlauf im Browser.
- **Playtest-Pflicht:** Aufgaben mit `requiresPlaytest` lassen sich erst nach einem bestandenen Playtest abschliessen.

> **Stand:** Der Server ist automatisch getestet, auch mit mehreren parallelen Prozessen, aber gegen einen simulierten Editor. Das Unity-Plugin wurde bisher nur gegen Assemblies von Unity 2021 kompiliert und noch nicht in einem echten Unity 6 ausgeführt.

## Installation

Voraussetzungen: Unity 6 und Node.js ab 22.13.

**1. Server bauen**

```sh
cd server
npm install
npm run build
```

**2. Unity-Paket hinzufügen:** In Unity *Window > Package Manager > + > Install package from disk…* und `unity-package/package.json` auswählen.

`hold`, `mouse` und `monkey` erreichen nur Skripte, die das *Input System* benutzen, nicht den alten Input Manager (`Input.GetKey`). Welches System dein Projekt verwendet, erkennt das Plugin selbst (siehe unten). `click_ui` braucht uGUI.

**3. In Claude Code eintragen**

```sh
claude mcp add unity --env UNITY_PROJECT_PATH=/pfad/zum/unity-projekt -- \
  node --disable-warning=ExperimentalWarning /pfad/zu/unity-mcp/server/dist/index.js
```

Ohne `UNITY_PROJECT_PATH` sucht der Server das Projekt vom Arbeitsverzeichnis aufwärts.

## Mit einem Team arbeiten

Der Prompt `team` (in Claude Code `/mcp__unity__team`) nimmt ein Ziel entgegen, plant die Aufgaben, startet Subagents und führt sie bis zum abschliessenden Test. Mehrere Claude-Sessions funktionieren genauso, denn das Board liegt im Unity-Projekt.

Der Ablauf pro Agent: `team_join`, dann wiederholt `task_next` → arbeiten → `task_update`.

Was gesperrt werden kann:

| Ressource | Bedeutung |
| --- | --- |
| `Assets/Scripts/Player` | Ordner mit allem darin |
| `Assets/Scenes/Main.unity` | ganze Szene |
| `Assets/Scenes/Main.unity#Level/Enemies` | ein Zweig der Szene |
| `editor` | der Editor selbst; während eines Playtests automatisch gesperrt |

Meldet sich ein Agent 20 Minuten lang nicht, werden seine Aufgaben und Sperren frei (änderbar mit `UNITY_MCP_LEASE_MINUTES`).

## Live-Dashboard

Bitte Claude um das Dashboard (Tool `dashboard`), oder starte es unabhängig von einer Session im Ordner des Unity-Projekts:

```sh
node --disable-warning=ExperimentalWarning /pfad/zu/unity-mcp/server/dist/index.js dashboard
```

Die Adresse ist normalerweise `http://127.0.0.1:7420/`. Pro Projekt läuft ein Dashboard. Startet es eine Claude-Session, endet es mit ihr. Die Oberfläche ist auf Englisch. Es zeigt nur an, ändert nichts und ist nur vom eigenen Rechner aus erreichbar.

## Erkennung des Input-Systems

`unity_status` meldet unter `input`, was eingestellt ist (*Active Input Handling*), ob das Paket installiert ist und welche Skripte noch das alte System lesen. `playtestInput` fasst es zusammen:

| Wert | Bedeutung |
| --- | --- |
| `ready` | Simulierte Eingaben kommen an. |
| `limited` | Die aufgeführten Skripte bemerken sie nicht. Playtests laufen, ihr Bericht enthält eine Warnung. |
| `unavailable` | Paket oder Einstellung fehlt. Schritte mit Eingaben werden mit einer Anleitung abgelehnt. |

Durchsucht werden die Skripte unter `Assets`, ohne `Editor`-Ordner und Pakete.

## Beispiel: Playtest

```json
{
  "scene": "Assets/Scenes/Main.unity",
  "steps": [
    { "do": "click_ui", "object": "Canvas/StartButton" },
    { "do": "wait_until", "object": "Player", "is": "exists" },
    { "do": "hold", "keys": ["d"], "seconds": 1.5 },
    { "do": "assert", "object": "Player", "component": "Transform", "member": "position.x", "is": ">", "value": 2 },
    { "do": "screenshot", "label": "Nach dem Laufen" },
    { "do": "monkey", "keys": ["w", "a", "s", "d", "space"], "seconds": 10, "seed": 7 }
  ]
}
```

## Tools

| Bereich | Tools |
| --- | --- |
| Team | `team_join`, `team_status`, `team_note`, `task_plan`, `task_next`, `task_update`, `task_clear`, `lock`, `dashboard` |
| Ansehen | `unity_status`, `unity_console`, `unity_hierarchy`, `unity_inspect`, `unity_screenshot` |
| Ändern | `unity_edit`, `unity_open_scene`, `unity_compile` |
| Testen | `unity_playtest` |

`unity_edit` führt mehrere Änderungen als Einheit aus: Schlägt eine fehl, werden alle Szenenänderungen des Aufrufs zurückgenommen. Danach macht Strg+Z sie rückgängig.

## Grenzen

- Die Sperren gelten für die `unity_*`-Tools. Bearbeitet ein Agent Dateien mit seinen eigenen Werkzeugen, muss er sich selbst an sie halten; die Anweisungen des Servers weisen ihn darauf hin.
- Alle Agents teilen sich einen Editor. Kompilieren und Playtests laufen deshalb nacheinander.
- `click_ui` löst den Klick direkt aus und prüft nicht, ob etwas das Element verdeckt.
- Screenshots des Spiels ausserhalb des Play Mode zeigen kein *Screen Space - Overlay*-UI.

## Aufbau

```
Agent ── stdio ── server (Node.js) ── HTTP auf 127.0.0.1 ── unity-package (Editor)
                     └── <Projekt>/.unity-mcp/board.db, von allen Servern geteilt
```

Das Plugin nimmt nur lokale Verbindungen mit einem zufälligen Token pro Editor-Sitzung an. Der Ordner `.unity-mcp` schliesst sich selbst von Git aus.

Tests: `cd server && npm test`
