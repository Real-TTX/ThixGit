# ThixGit auf dem Mac prüfen

ThixGit wird auf Windows entwickelt; der Mac-Teil läuft in der CI nur durch Build und Tests. Bitte auf einem Mac prüfen:

1. **Installieren:** dmg öffnen, nach „Programme“ ziehen, per Rechtsklick › Öffnen starten.
2. **Menü des Programms:** „Über ThixGit“ öffnet die Über-Seite, „Einstellungen …“ (⌘,) die Einstellungen, „ThixGit beenden“ (⌘Q) beendet.
3. **Menüleiste:** das Symbol (Vorlage, hell/dunkel) und sein Menü (ThixGit öffnen, Einstellungen, Log-Ordner, Beenden).
   **Anwendung ins Tray minimieren** an: im Dock nur, solange das Fenster offen ist; Cmd+W / der rote Knopf legt es weg, ThixGit bleibt
   in der Menüleiste. Aus (Einstellungen › Allgemein): kein Symbol in der Menüleiste, Schließen beendet ThixGit, ein normales Programm
   im Dock (auch beim nächsten Start).
4. **Bei der Anmeldung starten:** einschalten, abmelden, anmelden – ThixGit startet unsichtbar in der Menüleiste.
5. **MatCloud:** Einstellungen › Cloud › „Im Browser anmelden“, Code im Browser bestätigen; der Status unten links zeigt „Synchronisiert“.
6. **Nach einem Update:** startet ThixGit wieder in der Menüleiste; fragt macOS etwas neu ab (Ad-hoc-Signatur), bitte notieren.
7. **Anmeldedaten für Git (askpass, Credential-Helper):** `ThixGit.app/Contents/MacOS/ThixGit --self-test /tmp/st.txt` – die Zeilen
   „askpass“ und „credential helper“ müssen ok sein. Ein Token im Schlüsselbund schreibt ThixGit selbst (Security-Framework): ein Token,
   den eine ältere Version über `security` gespeichert hat, fragt einmal „ThixGit möchte auf den Schlüsselbund zugreifen“ – „Immer
   erlauben“; nach einem Update (Ad-hoc-Signatur) kann die Frage wiederkommen, bitte notieren.
   Mit einem Konto (GitHub-Token) ein privates https-Repository abrufen: es darf kein Terminal-Prompt kommen (notieren, ob der
   Schlüsselbund von git – osxkeychain – zuerst antwortet). Mit einem ssh-Schlüssel mit Passphrase: ThixGit fragt nach der Passphrase (sobald der Dialog da ist).
8. **Änderungen von außen:** eine Datei im geöffneten Repository im Finder/Editor ändern – die Ansicht aktualisiert sich (FSEvents).
9. **git finden:** ohne Xcode-Kommandozeilenwerkzeuge meldet ThixGit, dass git fehlt (statt des macOS-Dialogs), und bietet die
   Installation an (`xcode-select --install`, sobald die Seite dafür da ist); mit Homebrew-git nimmt es `/opt/homebrew/bin/git`. Die Zeile „git“ im Selbsttest muss ok sein.
10. **Commit-Graph:** Schrift der WIP-Zeile (Zeichen ✎ und −), Chips und Linien hell/dunkel, Rollen mit dem Trackpad.

Auffälligkeiten mit den Protokollen (Einstellungen › Erweitert › Protokolle) melden.
