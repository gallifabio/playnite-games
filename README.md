# Library HTML Exporter per Playnite

Esporta la libreria di Playnite in una pagina HTML responsiva: griglia di copertine con titolo, store, anno di uscita e disponibilità su GeForce NOW, più ricerca, filtri, ordinamento e salto alla lettera iniziale. Il tema chiaro o scuro segue il dispositivo; il pulsante in alto a destra lo cambia e il browser ricorda la scelta.

## Installazione

Apri `LibraryHtmlExporter_1.3.0.pext` con Playnite installato (oppure trascinalo nella finestra di Playnite) e riavvia. Richiede Playnite 10.

## Uso

- **Impostazioni**: Componenti aggiuntivi → Impostazioni estensioni → Generiche → Library HTML Exporter.
- **Esportazione manuale**: menu principale → Estensioni → Library HTML Exporter → Esporta ora.
- **Esportazione automatica**: parte dopo l'aggiornamento della libreria, quando il database è fermo da 15 secondi, così le altre estensioni (GeForce NOW compresa) hanno il tempo di finire. Eventuali errori compaiono nelle notifiche.

## Come funziona

**Store.** I titoli uguali (ignorando maiuscole, accenti, simboli e punteggiatura) diventano una sola scheda con tutti gli store. Se gli anni di uscita distano più del valore impostato (3) restano separati, per non unire un remake all'originale. Edizioni con nomi diversi non vengono unite.

**GeForce NOW.** Viene letta la caratteristica "NVIDIA GeForce NOW" assegnata da NVIDIA GeForce NOW Enabler. Se quell'estensione non è installata, badge e filtro non compaiono.

**Copertine.** Playnite salva le immagini sul disco senza conservarne l'indirizzo. L'estensione lo ricerca in quest'ordine: CDN di Steam, IGDB, estensione dello store, altre estensioni di metadati. Se non trova nulla crea una miniatura larga 300 px nella cartella `covers`. I risultati restano in cache: solo la prima esportazione è lenta. Con "Ricontrolla i link delle copertine a ogni esportazione" ogni link viene verificato e, se non funziona più, cercato di nuovo. Se un'immagine manca o non si carica, la pagina mostra una copertina predefinita con il titolo. La copertina online può essere diversa da quella scelta in Playnite; per usare sempre le tue, imposta "Solo miniature locali".

**GitHub.** Il push avviene da un clone privato nella cartella dati dell'estensione, senza mai forzare. Viene creato un commit solo se la pagina è cambiata. Un `index.html` non creato dall'estensione non viene sovrascritto. Se usi lo stesso repository del codice, imposta `gh-pages` come branch e, dopo la prima esportazione, scegli Settings → Pages → Deploy from a branch → `gh-pages`, `/ (root)`.

## Sviluppo

Pacchetto in container Linux (risultato in `dist/`):

    docker build --output dist .

Test (solo Windows):

    dotnet build tests/LibraryHtmlExporter.Tests.csproj -c Release
    tests\bin\Release\LibraryHtmlExporter.Tests.exe

`.github/workflows/build.yml` esegue i test su Windows e crea il pacchetto nel container a ogni push su `main` e a ogni pull request. Per pubblicare una release aggiorna la versione in `src/extension.yaml` e `src/LibraryHtmlExporter.csproj`, poi crea il tag corrispondente, ad esempio `v1.3.1`.
