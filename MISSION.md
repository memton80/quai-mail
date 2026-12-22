# Mission : terminer Quai Mail (à partir de la 0.14.0)

Tu travailles seul, sans me poser de questions. En cas de doute, prends l'option la plus sûre et la plus simple, note-la dans `docs/SUIVI.md` (section « Décisions ») et continue.

## Méthode

1. Lis le code et les docs. Lance les tests et note le point de départ (402 tests sous Linux, CI vert).
2. Crée la branche `travail/finition` depuis la branche principale.
3. Crée `docs/SUIVI.md` : une case à cocher par point ci-dessous. Tiens-le à jour. Si ton contexte est résumé ou si tu reprends la session, relis d'abord ce fichier et `MISSION.md`.
4. Pour chaque bug : écris un test qui échoue, corrige la cause, vérifie que le test passe. Pour chaque fonction : ajoute les tests de la logique.
5. Un commit par point, message en français. Toute la suite de tests passe avant chaque commit.
6. À la fin de chaque lot : pousse la branche, ouvre ou mets à jour une pull request en brouillon, vérifie le CI et répare-le avant le lot suivant.

## Lot 1 : les 9 bugs (les numéros de ligne sont indicatifs)

1. Pièces jointes envoyées « dans le corps » (PDF, photos, fréquent avec Apple Mail) invisibles : `MessageContent.cs:52`. Le plus urgent.
2. Répondre à un mail envoyé par soi-même : champ « À » vide : `ReplyBuilder.cs:36`.
3. Cliquer sur un mail pendant la rédaction le marque lu alors qu'il reste caché : `MailboxViewModel.cs:372`. Ne perds jamais le texte en cours.
4. F5 / Actualiser relit les dossiers mais pas la liste affichée : `MailboxViewModel.cs:142`.
5. La recherche montre des mails supprimés depuis un autre appareil : `MailCache.cs:99`.
6. Mail chiffré reçu : page blanche au lieu d'une explication : `MessageContent.cs`.
7. Faux mail venant de sa propre adresse jugé sûr, images chargées, quand le serveur n'a noté aucun échec d'authentification : `ReaderViewModel.cs:567`. L'absence de résultat ne vaut pas réussite.
8. Serveurs sans UIDPLUS : les brouillons s'empilent et un mail supprimé définitivement reste dans la liste : `MailKitMailService.cs:274` et `423`. Ne purge jamais d'autres mails que ceux visés.
9. Serveurs qui n'annoncent pas le rôle des dossiers : Corbeille et Envoyés traités comme ordinaires : `MailKitMailService.cs:480`.

## Lot 2 : l'essentiel

Modifier un compte ; liste des brouillons et reprise (locaux et dossier Brouillons) ; synchronisation lu / supprimé / étoile et actualisation des autres dossiers.

## Lot 3 : finir le reste

- Relire hors connexion un mail déjà lu ; boîte d'envoi en attente.
- Recherche : filtres date, expéditeur, pièce jointe ; recherche serveur sur plusieurs dossiers et depuis la boîte unifiée.
- Notifications : ouvrir le bon mail ; boutons « Répondre » et « Marquer lu ».
- Étoile depuis la liste, avec filtre et action sur la sélection.
- Transfert qui garde la mise en forme et les images.
- « Tout enregistrer » pour les pièces jointes.
- Ajouter un expéditeur sûr depuis les Réglages.
- Liens `mailto:` ouverts dans la rédaction de Quai Mail.
- Vérification des mises à jour aussi pendant l'utilisation.
- Taille et position de la fenêtre mémorisées, volets redimensionnables.

## Lot 4 : confort du quotidien

Signature de texte, carnet d'adresses et autocomplétion, boutons Archiver et Indésirable, trombone et aperçu dans la liste, alertes « objet vide » et « pièce jointe oubliée », annulation d'envoi, raccourcis répondre / transférer.

## Lot 5 : le reste

- Écrire : gras, listes, images ; glisser-déposer ; envoi programmé ; alias.
- Lire : conversations groupées ; tri ; marque répondu / transféré ; impression ; export .eml ; en-têtes complets ; recherche dans le mail ; taille du texte ; désabonnement en un clic (jamais automatique) ; invitations d'agenda ; fenêtre séparée.
- Ranger : créer, renommer, supprimer un dossier ; vider la corbeille ; tout marquer lu ; glisser vers un dossier ; règles de tri ; blocage d'expéditeur ; annuler suppression ou déplacement.
- Général : sauvegarde des réglages (sans mots de passe).
- Docs : mettre à jour README et guide (ils parlent de la 0.8 et de la 0.10), et le numéro de version.

## Hors périmètre (ne pas faire, seulement lister à la fin)

Activation OAuth Google / Microsoft (demande mon inscription, voir `docs/OAUTH.md`), signature de l'installateur, chiffrement OpenPGP et S/MIME, POP3 / Exchange, traduction.

## Règles strictes

- Jamais de `push` sur la branche principale, jamais de `push --force`, pas de fusion, pas de tag ni de release.
- N'envoie aucun vrai mail et ne te connecte à aucune vraie boîte : serveurs simulés ou locaux uniquement.
- Aucun mot de passe, jeton ou donnée personnelle dans le code, les tests ou les logs.
- Ne désactive, ne supprime et n'affaiblis aucun test ni aucune vérification de sécurité pour faire passer le CI.
- Pas de nouvelle dépendance sans la justifier dans `docs/SUIVI.md`.
- Un changement de format du cache ou des réglages doit migrer les données existantes sans perte.
- L'interface Windows ne peut pas être testée sous Linux : liste dans `docs/A-TESTER.md` ce que je dois vérifier à la main, et ne le présente jamais comme vérifié.
- Si un point bloque après 3 essais sérieux, note pourquoi dans `docs/SUIVI.md` et passe au suivant.

## Rapport final

Affiche : le contenu de `docs/SUIVI.md`, la sortie du dernier lancement des tests, l'état du CI, `git log --oneline` de la branche, le lien de la pull request, puis ce qui reste à faire par moi.
