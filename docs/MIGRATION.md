# Storage-Migration

Es wurde keine Migration vorhandener Storage-Daten ausgeführt. Vorhandene Videodatensätze speichern den Blobnamen, aber der Containername wird aus der Anwendungskonfiguration bezogen. Daher würde ein Wechsel von video-temp/videos-private zu video-uploads/video-finalized ohne Kopie vorhandene Videos für die Anwendung unauffindbar machen.

Für lokale und produktive Bestände ist vor einem Containerwechsel ein Dry Run erforderlich, der Blobpfade, Eigentümer, Versionen, Freigaben und Kenntnisnahmen inventarisiert und alte Zielcontainer unverändert lässt. Die Migration müsste finale Versionen serverseitig/storage-intern kopieren, Zielgröße und ETag dokumentieren und erst nach vollständiger Prüfung die Konfiguration umstellen. Kein Original darf automatisch gelöscht oder überschrieben werden.

Für den aktuellen Stand empfiehlt sich, die bestehenden Containerwerte beizubehalten. Ein späterer Umstieg auf video-uploads und video-finalized ist eine separate, genehmigungspflichtige Datenmigration; Compose-Volumes bleiben unangetastet.
