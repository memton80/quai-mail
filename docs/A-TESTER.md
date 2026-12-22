# À tester à la main (interface Windows)

L'interface WinUI ne peut pas être testée sous Linux. Ce qui suit est **codé mais pas vérifié à l'écran par un humain**. Le test de fumée du CI en couvre une partie (indiqué « CI »), sur une machine Windows sans écran réel, avec un serveur de test en mémoire : il ne remplace pas ces vérifications.

Conseil : essayez sur une copie de votre profil ou un compte mail secondaire.

## Lot 1 : bugs corrigés

- [ ] 1.1 Ouvrir un mail envoyé depuis un iPhone ou un Mac avec une photo et un PDF : les deux apparaissent sous les en-têtes et s'enregistrent. (CI : mail façon Apple Mail)
- [ ] 1.2 Dans **Envoyés**, ouvrir un de vos mails et **Répondre** : « À » contient le destinataire d'origine.
- [ ] 1.3 Commencer un message, puis cliquer sur un mail de la liste : il s'affiche, un bandeau « Brouillon en cours » propose **Reprendre**, et le texte revient intact. Même chose en cliquant sur le mail déjà choisi. (CI en partie)
- [ ] 1.4 Supprimer ou marquer lu un mail depuis le téléphone, puis `F5` : la liste suit, sans sauter ni perdre la sélection.
- [ ] 1.5 Supprimer un mail depuis le téléphone puis le chercher dans Quai Mail : il n'apparaît plus (ou disparaît en une seconde).
- [ ] 1.6 Ouvrir un mail chiffré (OpenPGP ou S/MIME) : un bandeau orange explique quoi faire. (CI : OpenPGP)
- [ ] 1.7 S'envoyer un mail à soi-même : il s'ouvre normalement chez Gmail, Yahoo, iCloud ; chez un fournisseur qui ne note pas DKIM / SPF, un bandeau « Mail à vérifier » apparaît, c'est voulu.
- [ ] 1.8 Avec un compte dont le serveur n'a pas UIDPLUS (rare : vieux serveurs d'hébergeurs) : écrire un brouillon pendant une minute, un seul brouillon dans le webmail.
- [ ] 1.9 Avec un hébergeur sans rôles annoncés : Envoyés, Corbeille, Brouillons ont leur icône et leur nom français, en haut du volet.

## Lot 2 : l'essentiel

- [ ] 2.1 Clic droit sur un compte, **Modifier ce compte…** : changer le nom affiché, puis le mot de passe ; un mauvais mot de passe est refusé sans rien casser. (CI : ouverture et enregistrement)
- [ ] 2.2 Fermer un message avec **Garder** : le bouton **Brouillons gardés** apparaît ; la liste s'ouvre, **reprendre** et **supprimer** marchent. (CI en partie)
- [ ] 2.2 Écrire un brouillon depuis le webmail ou le téléphone, l'ouvrir dans **Brouillons** : bandeau **Reprendre** (ou double-clic), le texte et les pièces jointes sont là. Après envoi, il n'est plus dans Brouillons.
- [ ] 2.3 Lire, marquer d'une étoile, puis supprimer un mail de la boîte de réception depuis le téléphone : Quai Mail suit en quelques secondes, sans `F5`.
- [ ] 2.3 La même chose dans un autre dossier : suivi au retour dans la fenêtre (après 2 minutes) ou dans les 5 minutes, sans clignotement du volet ni de la liste.
- [ ] 2.3 Couper le Wi-Fi pendant un quart d'heure, Quai Mail ouvert : aucun message d'erreur ne surgit tout seul.

## Lot 3 : finir le reste

- [ ] 3.1 Ouvrir quelques mails, couper le Wi-Fi, relancer Quai Mail : ces mails se rouvrent, pièces jointes comprises. (CI)
- [ ] 3.1 Première ouverture de cette version par-dessus la 0.14 : dossiers, mails et recherche sont là tout de suite (cache mis à niveau).
- [ ] 3.2 Sans Wi-Fi, envoyer un message : il va dans **Boîte d'envoi**, puis part seul au retour du Wi-Fi, une seule fois. Fermer Quai Mail pendant qu'il attend : un avertissement s'affiche. (CI en partie)
- [ ] 3.3 Bouton des filtres à côté de la recherche : expéditeur, dates, pièce jointe, avec et sans mots. (CI en partie)
- [ ] 3.4 « Chercher aussi sur le serveur » depuis un dossier, puis depuis « Toutes les boîtes de réception » : la progression s'affiche, les résultats arrivent au fur et à mesure.
- [ ] 3.5 Quai Mail ouvert mais en arrière-plan : cliquer sur une notification ouvre le bon mail. Quai Mail fermé (agent) : pareil.
- [ ] 3.6 Boutons **Répondre** et **Marquer comme lu** de la notification.
- [ ] 3.7 Cliquer sur l'étoile dans la liste (le mail ne s'ouvre pas), clic droit sur une sélection, filtre « Avec étoile ». (CI)
- [ ] 3.8 Transférer une lettre d'information : le destinataire (vous) voit la mise en forme et les images.
- [ ] 3.9 Mail avec plusieurs pièces jointes : **Tout enregistrer…**, choisir un dossier. (CI, sans le vrai sélecteur)
- [ ] 3.10 Réglages, Expéditeurs sûrs : ajouter une adresse, un domaine, puis `gmail.com` (refusé).
- [ ] 3.11 Cliquer sur une adresse mail dans un mail : la rédaction s'ouvre, préremplie. (CI)
- [ ] 3.13 Déplacer, redimensionner, agrandir la fenêtre, fermer, rouvrir : elle revient au même endroit. Essayer avec un deuxième écran, puis débranché.
- [ ] 3.14 Glisser les séparateurs (curseur ↔), double-clic pour la largeur d'origine, flèches au clavier ; relancer : les largeurs sont gardées.

## Lot 4 : confort du quotidien

- [ ] Écrire un message de plusieurs lignes et se l'envoyer : les retours à la ligne sont là à l'arrivée (bug corrigé).
- [ ] 4.1 Clic droit sur le compte, **Modifier ce compte…**, remplir la signature ; nouveau message, réponse, transfert : elle est au-dessus de la citation. Changer « De » : elle suit. (CI en partie)
- [ ] 4.2 Taper deux lettres dans « À » : des noms sont proposés ; en choisir un à la souris, puis au clavier (flèche bas, Entrée) ; en ajouter un deuxième après la virgule. Réglages, Carnet d'adresses : ajouter, retirer.
- [ ] 4.3 **Archiver** et **Indésirable** dans la barre du mail et par clic droit ; dans Indésirables, « Ce n'est pas un indésirable ». Rétrécir la fenêtre : les boutons en trop passent dans « … ».
- [ ] 4.4 Trombone et aperçu dans la liste ; les couper dans les Réglages. (CI)
- [ ] 4.5 Envoyer sans objet, puis en écrivant « ci-joint » sans fichier : une question à chaque fois. (CI en partie)
- [ ] 4.6 Envoyer, puis **Annuler** dans le bandeau : le message revient. Laisser passer le délai : il part. Fermer la fenêtre pendant le délai : il part. (CI en partie)
- [ ] 4.7 `Ctrl+R`, `Ctrl+Maj+R`, `Ctrl+L` sur un mail ouvert ; aucun effet pendant qu'on écrit.

## Lot 5 : le reste

Écrire

- [ ] 5.1 Gras, italique, souligné, puces, numéros et image par les boutons, puis `Ctrl+B`, `Ctrl+I`, `Ctrl+U` ; `Entrée` dans une liste ajoute une ligne. S'envoyer le message : même rendu dans Gmail ou Outlook. (CI : gras, puces, image, reprise du brouillon)
- [ ] 5.1 Coller du texte copié d'une page web (il arrive sans ses polices ni ses couleurs), puis une capture d'écran (elle se place dans le texte), puis un fichier copié dans l'Explorateur (il devient une pièce jointe).
- [ ] 5.1 Taper « € » et d'autres caractères d'`AltGr` dans un message : ils s'écrivent.
- [ ] 5.1 Écrire un message sans mise en forme : il arrive en texte simple, comme avant.
- [ ] 5.2 Glisser un ou plusieurs fichiers de l'Explorateur sur un message, y compris sur le texte ; glisser un dossier : refusé, avec une explication.
- [ ] 5.3 Horloge à côté d'Envoyer : les moments proposés sont justes ; programmer dans deux minutes, laisser Quai Mail ouvert : le message part à l'heure. Fermer Quai Mail avec un message programmé : il prévient. (CI : programmé puis repris)
- [ ] 5.4 Ajouter un alias au compte, l'écrire dans **De** ; répondre à un mail reçu sur cet alias : la réponse part de lui. Votre fournisseur peut le refuser ou le réécrire.

Lire

- [ ] **Police des mails** (bug corrigé) : les mails s'affichent en Segoe UI et non plus en Times, les citations ont une barre à gauche. Ouvrir quelques lettres d'information : leur mise en page est intacte, en thème clair et sombre. (CI : feuille de style appliquée)
- [ ] **Thème sombre** : une réponse écrite depuis Gmail ou Outlook et une lettre d'information s'affichent sur fond clair ; un mail en texte simple, sur fond sombre. Dire si ce fond clair vous gêne. (CI : clarté mesurée)
- [ ] 5.5 Menu **Tous**, **Grouper par conversation** : un échange tient sur une ligne ; clic sur le nombre pour déplier et replier ; le choix est gardé. (CI)
- [ ] 5.6 Trier par expéditeur, objet, taille, puis revenir aux plus récents. (CI : par expéditeur)
- [ ] 5.7 Répondre, puis transférer un mail : la flèche apparaît dans la liste, et sur le site de votre fournisseur. (CI : réponse)
- [ ] 5.8 `Ctrl+P` : la boîte d'impression de Windows s'ouvre ; imprimer sur papier ou en PDF, expéditeur et date en tête. (CI : PDF, sans la boîte de dialogue)
- [ ] 5.9 Menu **…**, enregistrer en .eml : le fichier s'ouvre dans un autre logiciel de mail. (CI : fichier identique)
- [ ] 5.10 En-têtes complets : le texte se sélectionne et se copie. (CI)
- [ ] 5.11 `F3`, taper un mot : surligné et compté ; `F3` et `Maj+F3` passent de l'un à l'autre, `Échap` ferme. (CI : nombre de mots trouvés)
- [ ] 5.12 `Ctrl` `+` et `Ctrl` `-` au clavier principal et au pavé numérique, puis `Ctrl` `0` ; relancer : la taille est gardée.
- [ ] 5.13 Lettre d'information : **Se désabonner de cette liste** demande confirmation et dit à qui la demande est envoyée ; « Annuler » n'envoie rien.
- [ ] 5.14 Se faire inviter depuis Google Agenda ou Outlook : date et heure justes ; **Accepter** prépare la réponse ; une fois envoyée, l'organisateur vous voit « accepté ». (CI : lecture et réponse préparée)
- [ ] 5.15 Ouvrir deux mails dans leurs fenêtres : répondre, supprimer, fermer ; fermer la fenêtre principale ferme tout. (CI : une fenêtre)

Ranger

- [ ] 5.16 Clic droit sur un dossier : créer, créer un sous-dossier, renommer (avec un accent), supprimer ; vérifier sur le site de votre fournisseur. (CI)
- [ ] 5.17 Vider la corbeille : le nombre annoncé est juste, et la confirmation est demandée.
- [ ] 5.18 Tout marquer comme lu sur un dossier qui a beaucoup de non lus.
- [ ] 5.19 Glisser un mail, puis une sélection, vers un dossier : la légende « Déplacer vers… » suit la souris ; un dossier d'un autre compte refuse.
- [ ] 5.20 Clic droit, **Toujours ranger dans** ; une règle plus fine dans les Réglages ; s'envoyer un mail qui y répond : il est rangé, et la notification ne ment pas.
- [ ] 5.21 Bloquer un expéditeur (depuis une adresse à vous), s'écrire depuis cette adresse : indésirables, sans notification, Quai Mail ouvert puis fermé ; débloquer dans les Réglages.
- [ ] 5.22 Supprimer, puis **Annuler** dans le bandeau ; pareil après un déplacement et un archivage. (CI : déplacement)

Général

- [ ] 5.23 Réglages, **Sauvegarder…**, puis **Restaurer…** sur un autre ordinateur (ou une autre session de Windows) : comptes, contacts et règles sont là, mots de passe à ressaisir. (CI : même ordinateur)
- [ ] 5.25 Mettre à jour depuis la 0.14 : comptes, réglages, brouillons, expéditeurs sûrs et cache sont intacts. (CI : mise à jour en place)
- [ ] Volet de rédaction étroit (fenêtre réduite) : Envoyer reste en haut, l'état du brouillon tient sur une ligne. (CI)
- [ ] Lecteur d'écran (Narrateur) : les nouveaux boutons ont un nom.
