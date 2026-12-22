# Guide de Quai Mail

> **Nouveautés de la version 0.15.** Écrire : gras, listes, images, signature, carnet d'adresses, alias, envoi programmé, annulation d'envoi. Lire : conversations, tri, impression, recherche dans un mail, taille du texte, fenêtre séparée, invitations d'agenda, mails déjà lus sans connexion. Ranger : dossiers à créer et renommer, archives, étoiles, règles de tri, expéditeurs bloqués, **Annuler** après un déplacement. Et : modifier un compte, brouillons gardés, boîte d'envoi, sauvegarde des réglages.

## La fenêtre

Trois volets, de gauche à droite :

| Volet | Contenu |
|---|---|
| **Comptes et dossiers** | en haut, le bouton ≡ (réduit le volet) puis **Nouveau message** ; vos comptes mail et leurs dossiers (Boîte de réception, Envoyés…), avec le nombre de mails non lus ; en bas, **Ajouter un compte** et **Réglages** |
| **Mails** | les mails du dossier choisi : expéditeur, objet, début du texte, date ; les non lus en gras, un trombone pour une pièce jointe, une étoile, une flèche si vous avez répondu ou transféré |
| **Lecture** | le mail ouvert : expéditeur, destinataires, date, pièces jointes, puis son contenu ; ou le message que vous écrivez |

Sur l'icône de Quai Mail dans la barre des tâches, une **pastille rouge** indique le nombre de mails non lus de toutes vos boîtes de réception (le même nombre que « Toutes les boîtes de réception » ; « 9+ » au-delà de 9). Elle disparaît quand tout est lu et se coupe dans les réglages.

Glissez les séparateurs entre les volets pour changer leur largeur (double-clic : largeur d'origine). La fenêtre se rouvre où vous l'avez laissée.

### Raccourcis clavier

| Touches | Effet |
|---|---|
| `Ctrl+N` | nouveau message |
| `Ctrl+R`, `Ctrl+Maj+R`, `Ctrl+L` | répondre, répondre à tous, transférer |
| `Ctrl+F` | chercher dans vos mails |
| `F3`, `Maj+F3` | chercher dans le mail ouvert, mot suivant ou précédent |
| `F5` | actualiser les dossiers et la liste |
| `Ctrl+P` | imprimer le mail ouvert |
| `Ctrl` `+`, `Ctrl` `-`, `Ctrl` `0` | agrandir, réduire, rétablir le texte du mail |
| `Ctrl+B` | réduire ou déployer le volet de gauche ; dans le texte d'un message, mettre en gras |
| `Ctrl+A`, `Suppr` | dans la liste : tout choisir, supprimer les mails choisis |
| `Tab`, flèches | passer d'un volet à l'autre, parcourir dossiers et mails |

**Envoyer** n'a volontairement pas de raccourci : une touche tapée par erreur n'envoie jamais un mail.

## Ajouter un compte

1. **Ajouter un compte** (en bas à gauche).
2. Saisissez votre **adresse mail** : Quai Mail cherche aussitôt les réglages du serveur :
   - pour les grands fournisseurs (Gmail, Yahoo, iCloud, Orange, Free, SFR, La Poste…), il les connaît déjà, sans rien demander à personne ;
   - sinon, il lit ceux que votre fournisseur publie lui-même sur son site (autoconfiguration) ;
   - à défaut, il propose les réglages habituels (`imap.` et `smtp.` suivis de votre domaine), à corriger si besoin dans **Réglages du serveur**.
3. Saisissez votre **mot de passe**. Gmail, Yahoo, iCloud et quelques autres demandent un **mot de passe d'application** : un mot de passe à part, créé dans les réglages de sécurité de votre compte chez eux. Quai Mail vous le signale.
4. **Ajouter** : Quai Mail se connecte pour vérifier (réception IMAP et envoi SMTP, **sans rien envoyer**). En cas d'échec, il dit pourquoi (serveur introuvable, mot de passe refusé, certificat non fiable…) et rien n'est enregistré.

Le mot de passe est gardé dans le **coffre de Windows** (Gestionnaire d'identification), jamais dans un fichier. Les connexions sont toujours chiffrées (SSL / TLS ou STARTTLS) et le certificat du serveur toujours vérifié : un certificat non fiable est refusé, sans possibilité de l'ignorer.

### Gmail, Outlook.com, Hotmail

- **Gmail** : utilisez un **mot de passe d'application** (compte Google, Sécurité, validation en deux étapes activée, « Mots de passe des applications »), saisi à la place de votre mot de passe habituel.
- **Outlook.com, Hotmail, Live** : Microsoft n'accepte plus les mots de passe pour ces adresses ; elles ne peuvent pas encore être ajoutées.

Les boutons **Se connecter avec Google** et **Se connecter avec Microsoft** sont visibles mais grisés, marqués **à venir** : la connexion par le navigateur (page officielle de Google ou de Microsoft, sans que Quai Mail voie votre mot de passe) arrive dans une prochaine version.

### Modifier, retirer un compte

Clic droit sur le compte (ou l'un de ses dossiers) :

- **Modifier ce compte…** : nom affiché, mot de passe, serveurs, **signature** et **alias**. Quai Mail vérifie la connexion avant d'enregistrer. L'adresse elle-même ne se change pas : c'est un autre compte.
- **Alias** : les autres adresses qui arrivent dans cette boîte, une par ligne (« Boutique <contact@exemple.fr> »). Elles apparaissent dans **De** quand vous écrivez, et une réponse part de l'adresse à laquelle on vous a écrit. Votre fournisseur doit accepter l'envoi depuis cet alias.
- **Retirer ce compte de Quai Mail…** : ses réglages, son mot de passe et son cache disparaissent de cet ordinateur ; vos mails restent sur le serveur.

## Dossiers et mails

- **Replier un compte** : cliquez sur sa ligne (la flèche ▾ devant l'adresse) ; ses dossiers disparaissent du volet et la ligne montre ses mails non lus (sans les Indésirables ni la Corbeille). Un autre clic les fait revenir. Au clavier : `Entrée` ou `Espace` sur la ligne du compte, `←` pour replier, `→` pour déplier, et `←` sur un dossier remonte à son compte. Chaque compte reste replié ou déplié d'un lancement à l'autre, mises à jour comprises ; le dossier affiché reste affiché quand on replie son compte.
- **Réduire le volet de gauche** : le bouton ≡ en haut du volet (ou `Ctrl+B`) le réduit en une colonne d'icônes, pour laisser plus de place aux mails. On y voit « Nouveau message », la boîte unifiée et un rond à initiales par compte, avec une pastille de mails non lus ; un clic sur un compte ouvre sa boîte de réception (les dossiers se retrouvent en redéployant le volet). « Ajouter un compte » et « Réglages » restent en bas, avec une info-bulle. Le choix est gardé d'un lancement à l'autre, mises à jour comprises.
- Les dossiers particuliers (Boîte de réception, Brouillons, Envoyés, Archives, Indésirables, Corbeille) viennent en premier, puis les autres, sous-dossiers en retrait.
- La liste montre les 50 mails les plus récents ; **Afficher les mails plus anciens**, en bas de la liste, charge les 50 suivants.
- Le bouton **Tous**, en haut de la liste, filtre (non lus, lus, avec étoile), trie (récents, anciens, expéditeur, objet, taille) et **groupe par conversation** : une seule ligne pour un échange, à déplier d'un clic. Un tri autre que par date porte sur les 2 000 mails les plus récents du dossier.
- Quai Mail garde une copie des dossiers, des en-têtes et des mails que vous avez ouverts (cache) : ils s'affichent tout de suite au démarrage et **se relisent sans connexion**, pièces jointes comprises. Si un serveur est injoignable, un bandeau le dit et le cache reste affiché.
- Ce que vous lisez, supprimez ou marquez d'une étoile sur un autre appareil suit tout seul : aussitôt dans la boîte de réception, dans les 5 minutes pour les autres dossiers.
- Ouvrir un mail le marque lu sur le serveur.
- **Clic droit sur un dossier** : nouveau dossier ou sous-dossier, renommer, supprimer (ses mails vont d'abord dans la corbeille), **Tout marquer comme lu**, et sur la corbeille ou les indésirables, **Vider**. Les dossiers particuliers (Envoyés, Corbeille…) ne se renomment ni ne se suppriment.
- Avec plusieurs comptes, **Toutes les boîtes de réception** (en haut) les réunit, du plus récent au plus ancien.
- **Réception en direct** : les nouveaux mails arrivent tout seuls en haut de la liste, sans rien actualiser. Si Quai Mail n'est pas au premier plan, une notification de Windows les annonce (expéditeur et objet) ; un clic dessus ouvre le mail, **Répondre** prépare la réponse, **Marquer comme lu** s'en occupe sans ouvrir la fenêtre. Les notifications se coupent dans les **Réglages**. Après une coupure (veille, réseau), Quai Mail se reconnecte tout seul et annonce ce qui est arrivé entre-temps.
- **Quai Mail fermé : l'agent de notification** prend le relais. C'est la petite icône de Quai Mail dans la zone de notification (la flèche ^ des **icônes cachées**, à droite de la barre des tâches). Il surveille vos boîtes de réception et annonce chaque nouveau mail par une notification de Windows (expéditeur et objet) ; un clic dessus ouvre ce mail dans Quai Mail. Il est sobre : **moins de 10 Mo de mémoire**, aucune activité en attendant un mail (le serveur le prévient, il ne l'interroge pas), et il se met en pause pendant que Quai Mail est ouvert (jamais deux notifications pour le même mail). En sortie de veille, il vérifie tout de suite. Clic droit sur son icône :
  - **Ouvrir Quai Mail** (aussi par un simple clic sur l'icône) ;
  - **Lancer avec Windows** : coché, l'agent démarre à l'ouverture de votre session (activé d'office la première fois, sur une copie installée) ; décochez pour qu'il ne démarre plus avec Windows. Le Gestionnaire des tâches (onglet « Applications de démarrage ») peut aussi le couper, Quai Mail respecte ce choix ;
  - **Arrêter l'agent** : il s'arrête tout de suite (il revient à la prochaine fermeture de Quai Mail, ou au prochain démarrage de Windows si « Lancer avec Windows » est coché).
  Pour ne plus du tout l'utiliser : **Réglages → Prévenir des nouveaux mails quand Quai Mail est fermé**. L'agent démarre quand vous fermez Quai Mail ; il ne fait rien s'il n'y a aucun compte. Les mails arrivés pendant que l'ordinateur était éteint ne sont pas annoncés : Quai Mail les montre à l'ouverture.

## Chercher

Tapez quelques mots dans **Rechercher** (`Ctrl+F`) en haut de la liste, puis `Entrée` : Quai Mail cherche dans tous vos comptes et dossiers déjà ouverts sur cet ordinateur (objet, expéditeur, et texte des mails déjà lus), sans tenir compte des accents ni des majuscules, même sans connexion.

- Le bouton à droite du champ ajoute des **filtres** : expéditeur, dates, avec une pièce jointe. Ils marchent avec ou sans mots.
- **Chercher aussi sur le serveur (tous les dossiers)** complète avec le texte de tous vos mails, dossier par dossier. Depuis « Toutes les boîtes de réception », tous les comptes sont parcourus.
- Videz le champ pour revenir au dossier.

## Ranger

- **Choisir plusieurs mails** : `Ctrl+A` dans la liste (ou clic droit, **Tout sélectionner**) les choisit tous ; `Ctrl` + clic ajoute ou retire un mail, `Maj` + clic choisit tous ceux d'entre deux. Le mail ouvert reste affiché et aucun autre ne s'ouvre (ni n'est marqué lu). Seuls les mails déjà affichés sont concernés : **Afficher les mails plus anciens**, en bas de la liste, en ajoute d'autres.
- **Clic droit** sur un mail choisi : le menu vaut pour toute la sélection (« Supprimer les 12 mails », « Marquer les 12 mails comme lus »…) ; sur un mail non choisi, pour lui seul.
- **Supprimer** (touche `Suppr`, bouton corbeille en haut du mail, ou clic droit) : les mails vont dans la **corbeille** de leur compte. Depuis la corbeille (ou si le compte n'en a pas), la suppression est **définitive** : Quai Mail demande confirmation, une seule fois pour toute la sélection, « Annuler » étant le choix par défaut.
- **Annuler** : après une suppression (vers la corbeille), un déplacement ou un archivage, un bandeau propose quelques instants de remettre les mails à leur place.
- **Archiver** sort un mail de la boîte de réception sans le supprimer ; **Indésirable** l'envoie dans les indésirables (et « Ce n'est pas un indésirable » l'en sort). Si votre serveur n'a pas ce dossier, Quai Mail propose de le créer.
- **Étoile** : un clic sur l'étoile d'une ligne, sans ouvrir le mail.
- **Marquer comme lu / non lu** : clic droit sur le mail ou la sélection (seul le choix utile s'affiche, les deux si la sélection mêle lus et non lus).
- **Déplacer** : glissez les mails vers un dossier du volet de gauche, ou clic droit, **Déplacer vers**, puis le dossier (pour des mails d'un seul compte).

### Règles de tri et expéditeurs bloqués

- **Toujours ranger dans** (clic droit sur un mail) range ce mail, puis tous les prochains du même expéditeur. Les **Réglages** permettent des règles plus fines : si l'expéditeur ou l'objet contient un texte, ranger dans un dossier, marquer comme lu, mettre une étoile.
- **Bloquer l'expéditeur…** met ce mail dans les indésirables, et les prochains du même expéditeur aussi, sans notification. Rien n'est supprimé.
- Les règles s'appliquent **quand Quai Mail est ouvert** ; ce qui est arrivé entre-temps est rattrapé à l'ouverture. Les mails déjà là ne bougent pas. Pour des règles actives en permanence, utilisez aussi celles du site de votre fournisseur.

## Lire un mail

Choisissez un mail dans la liste : il s'affiche à droite, ou **dans sa propre fenêtre** (menu **…**, « Ouvrir dans une fenêtre »). En haut, les boutons répondent, archivent, suppriment, marquent lu ou non lu, ajoutent une étoile ; si le volet est étroit, les derniers passent dans le menu **…**.

Ce menu propose aussi :

- **Imprimer…**, avec l'expéditeur, les destinataires et la date en tête de page ;
- **Rechercher dans ce mail** (`F3`) ;
- **Agrandir / Réduire le texte** : la taille choisie est gardée pour tous les mails ;
- **Enregistrer le mail (.eml)…**, tel qu'il a été reçu, pièces jointes comprises ;
- **En-têtes complets…**, pour comprendre d'où vient un mail ;
- **Ajouter l'expéditeur au carnet d'adresses**, **Bloquer l'expéditeur…**

**Mail chiffré** (OpenPGP, S/MIME) : Quai Mail ne sait pas encore le déchiffrer ; il le dit, et l'enregistrer en .eml permet de l'ouvrir avec Kleopatra ou un autre logiciel.

### Se désabonner d'une liste

**Se désabonner de cette liste** apparaît sur les lettres d'information qui le permettent. Rien n'est jamais automatique : Quai Mail demande toujours confirmation. Si l'expéditeur est authentifié et accepte le désabonnement en un clic, la demande est envoyée à son site ; sinon, Quai Mail ouvre sa page dans votre navigateur ou prépare le mail de désabonnement, que vous envoyez vous-même. Pour un courrier non sollicité, bloquez plutôt l'expéditeur : se désabonner lui confirmerait que votre adresse est active.

### Invitations d'agenda

Un mail d'invitation (Google Agenda, Outlook…) affiche quoi, quand (à l'heure de votre ordinateur), où et par qui. **Accepter**, **Peut-être** et **Refuser** préparent la réponse que l'agenda de l'organisateur comprend ; elle part quand vous cliquez sur **Envoyer**. Quai Mail n'a pas d'agenda : notez le rendez-vous dans le vôtre.

### Contenu et liens

Le contenu d'un mail vient de l'extérieur : Quai Mail le traite comme tel.

- **Rien d'actif** : les scripts, cadres, formulaires et autres pièges sont retirés avant l'affichage, et l'affichage lui-même n'exécute aucun programme.
- **Images distantes bloquées** : les images hébergées sur Internet servent souvent à savoir quand et où vous lisez un mail (« pixel espion »). Elles ne sont pas chargées ; un bandeau l'indique, et **Afficher les images** les charge pour ce mail-là. Les images jointes au mail s'affichent toujours. Le réglage **Bloquer les images distantes** permet de toujours les afficher.
- **Liens** : un clic sur un lien n'ouvre rien directement. Quai Mail montre d'abord **l'adresse réelle** et le site visé (le texte d'un lien peut montrer une autre destination que la vraie, ce que font les arnaques) ; **Ouvrir** lance votre navigateur. Seuls les liens web et `mailto:` sont acceptés.
- Un mail sans version mise en forme s'affiche en texte, avec ses liens cliquables (même confirmation).
- **Thème sombre** : un mail qui choisit ses propres couleurs reste sur fond clair, comme son auteur l'a vu, pour rester lisible. Les autres suivent le thème.

### Expéditeurs sûrs et mode méfiant

Un mail dont l'expéditeur n'est pas dans vos **expéditeurs sûrs** est lu en **mode méfiant** : un bandeau le signale, ses images distantes restent bloquées et la confirmation d'un lien le rappelle. Quai Mail y relève aussi, sans rien envoyer sur Internet, les indices d'hameçonnage :

- **contrôles d'authentification en échec** (DMARC, ou SPF sans signature DKIM valable), tels que notés par votre serveur de réception : l'expéditeur est peut-être usurpé, le bandeau est rouge ;
- un **nom affiché** qui contient une autre adresse (« service@paypal.com » envoyé depuis une autre adresse) ;
- des **réponses** qui partiraient vers un autre domaine que celui de l'expéditeur ;
- un **domaine sosie** d'un domaine connu (`paypa1.com`, `exarnple.org`), ou écrit en caractères internationaux qui imitent un nom latin ;
- un **lien trompeur** (son texte annonce un site, il mène à un autre ; la confirmation le dit en premier) ou qui mène à une adresse IP.

**Faire confiance**, dans le bandeau, ajoute l'expéditeur à vos expéditeurs sûrs : cette adresse, ou tout son domaine (impossible pour une messagerie ouverte à tous comme gmail.com ou orange.fr, où n'importe qui crée une adresse). Leurs mails s'affichent ensuite normalement, images comprises. Un mail venant de votre propre adresse n'est jugé sûr que si votre serveur a pu vérifier qu'il vient bien de vous : n'importe qui peut écrire votre adresse à la place de la sienne. Un expéditeur sûr dont un mail échoue aux contrôles d'authentification perd la confiance pour ce mail-là : quelqu'un se fait peut-être passer pour lui. La liste se complète et se gère dans les **Réglages** (section **Expéditeurs sûrs**) et reste sur cet ordinateur.

### Mails signés (OpenPGP)

Un mail signé en OpenPGP (PGP/MIME, comme ceux de Thunderbird, Kleopatra, Mailvelope ou Proton Mail) affiche un **bandeau de signature** au lieu d'une pièce jointe `signature.asc`. Quai Mail cherche la clé qui a signé parmi **vos clés**, puis dans **Kleopatra** s'il est installé (clés de vos correspondants que vous y avez mises), puis sur **keys.openpgp.org** (seule l'empreinte de la clé est envoyée, jamais l'adresse de l'expéditeur ni rien du mail). Sur keys.openpgp.org, une clé ne porte une adresse que si son propriétaire l'a confirmée par mail.

| Bandeau | Ce qu'il veut dire |
|---|---|
| **Signature vérifiée** (vert) | le mail n'a pas été modifié depuis sa signature, et la clé porte l'adresse de l'expéditeur ; le bandeau dit d'où vient la clé et son empreinte |
| **Mail signé — clé inconnue** (orange) | la clé n'est ni à vous, ni dans Kleopatra, ni publiée : impossible de savoir qui a signé. Si la recherche automatique est coupée, **Chercher sur keys.openpgp.org** la lance pour ce mail ; si le serveur n'a pas répondu, **Réessayer** |
| **Signé, mais pas par l'expéditeur affiché** (orange) | la signature est bonne, mais la clé appartient à une autre adresse (ou n'en a aucune de confirmée) : rien ne prouve que l'expéditeur en est l'auteur |
| **Signé avec une clé expirée ou révoquée** (orange) | ne vous fiez pas à cette signature |
| **Signature invalide** (rouge) | le mail a été modifié après sa signature, ou la signature est fausse : ne vous fiez pas à son contenu |

Une clé reçue de keys.openpgp.org est gardée sur cet ordinateur (une révocation éventuelle est relue au bout d'une semaine) : le même correspondant est vérifié ensuite sans connexion. La recherche automatique se coupe dans les **Réglages** (**Chercher les clés des mails signés**).

## Écrire

- **Nouveau message** (`Ctrl+N`), ou, depuis un mail ouvert, **Répondre**, **Répondre à tous** ou **Transférer** (boutons en haut du mail).
- **De** : le compte d'envoi, ou l'un de ses alias. **À** : une ou plusieurs adresses séparées par des virgules ; Quai Mail propose les noms de votre carnet pendant que vous tapez. **Cc / Cci** affiche la copie et la copie cachée (les destinataires en Cci ne sont vus par personne).
- La réponse reprend l'objet (« Re: ») et cite le mail d'origine (lignes « > ») ; la réponse à tous ajoute les autres destinataires, jamais vous-même ; le transfert (« TR: ») reprend le mail **avec sa mise en forme, ses images** et ses pièces jointes.
- **Mise en forme** : gras, italique, souligné, listes à puces ou numérotées, images, par les boutons au-dessus du texte. Un texte collé perd ses polices et ses couleurs : l'écran montre ce qui partira. Sans mise en forme, le message part en texte simple.
- **Joindre** ajoute des fichiers ; vous pouvez aussi les **glisser sur le message** ou les coller. Ils sont copiés dans le brouillon (déplacer ou effacer l'original ne change rien). Cliquez sur une pièce jointe pour la retirer.
- **Signature** : celle du compte (**Modifier ce compte…**) est ajoutée sous votre texte, au-dessus de la citation.

**Envoyer** est le seul moyen d'envoyer un mail. Avant l'envoi, Quai Mail vérifie les adresses (une seule erreur, et rien ne part) et prévient si l'objet est vide, ou si votre texte parle d'une pièce jointe absente. Le mail envoyé est rangé dans votre dossier Envoyés.

- **Annuler** : pendant 10 secondes (réglable), un bandeau permet de reprendre le message.
- **Envoyer plus tard** (l'horloge à côté d'Envoyer) : ce soir, demain matin, ou le moment de votre choix. Quai Mail doit être ouvert à ce moment-là, sinon le message part à sa prochaine ouverture.
- **Boîte d'envoi** : sans connexion, le message y attend et part tout seul dès que le serveur répond, tant que Quai Mail est ouvert. Si la connexion est coupée pendant l'envoi, Quai Mail ne le renvoie pas de lui-même (il est peut-être déjà parti) et vous demande.

### Brouillons

Ce que vous écrivez est enregistré sur cet ordinateur toutes les 5 secondes, et copié dans le dossier Brouillons de votre compte toutes les 30 secondes (sans connexion, la copie attend ; l'heure du dernier enregistrement s'affiche en haut du message). Fermer le message (croix) demande **« Garder ce brouillon ? »** : **Garder** le conserve (sur l'ordinateur et dans Brouillons) et Quai Mail le rouvre au prochain démarrage ; **Supprimer** l'efface partout ; **Annuler** le laisse ouvert. Une mise à jour ou un plantage ne le perd jamais.

- **Brouillons gardés**, en haut à gauche, liste ceux de cet ordinateur : un clic les reprend.
- Un brouillon commencé sur votre téléphone ou un site web se reprend aussi : ouvrez-le dans le dossier **Brouillons**, puis **Reprendre**.
- Cliquer sur un mail pendant que vous écrivez l'affiche ; votre message est mis de côté, et un bandeau permet d'y revenir.

### Carnet d'adresses

Quai Mail retient les adresses à qui vous écrivez et les propose ensuite. Dans les **Réglages** (section **Carnet d'adresses**) : ajouter ou retirer un contact, ou couper cette mémoire. Le carnet reste sur cet ordinateur.

## Signer vos mails (OpenPGP / GPG)

Une signature OpenPGP prouve à vos correspondants que le mail vient bien de vous et qu'il n'a pas été modifié en route (Thunderbird, Kleopatra, GnuPG, Mailvelope… la vérifient). Quai Mail signe avec **votre clé existante**, sans rien installer de plus.

1. **Copiez votre clé dans Quai Mail** : **Réglages**, **Signature des mails (OpenPGP / GPG)**.
   - **Kleopatra (Gpg4win) ou GnuPG installé** : Quai Mail le trouve tout seul à chaque ouverture des Réglages et affiche vos clés de signature (identité, empreinte, date d'expiration). Cliquez sur **Importer** à côté de la clé, tapez sa phrase de passe (celle que demande Kleopatra ; laissez vide si la clé n'en a pas), puis **Importer**. La clé est **copiée** dans Quai Mail : elle y reste, protégée par la même phrase de passe, même si vous désinstallez Kleopatra ; rien n'est modifié dans Kleopatra et aucun fichier n'est écrit en chemin. Si vous prolongez la clé dans Kleopatra, le bouton devient **Mettre à jour**. Une clé gardée sur une carte à puce est signalée mais ne peut pas être copiée.
   - **Sinon**, exportez la clé secrète (Kleopatra : clic droit sur la clé, **Sauvegarder les clés secrètes…**, format armuré `.asc` ; ligne de commande : `gpg --export-secret-keys --armor vous@exemple.fr > cle.asc`), puis **Importer une clé…** et choisissez ce fichier. Supprimez ensuite le fichier exporté.
2. La clé apparaît dans la liste de Quai Mail avec son identité, son empreinte et sa date d'expiration.
3. Écrivez un message depuis l'adresse de la clé : le bouton **Signer** de la rédaction est activé d'office (cliquez dessus pour l'enlever, pour ce message). Sa bulle indique la clé utilisée.
4. **Envoyer** : Quai Mail demande la **phrase de passe** de la clé, signe, puis envoie. Une phrase refusée est redemandée ; **Annuler** n'envoie rien.

La phrase de passe n'est jamais enregistrée : Quai Mail la garde en mémoire jusqu'à sa fermeture (**Oublier les phrases de passe** dans les Réglages pour qu'elle soit redemandée). La clé importée reste protégée par cette phrase de passe, dans `%LOCALAPPDATA%\QuaiMail\pgp`. **Retirer cette clé** (Réglages) l'enlève de Quai Mail ; elle reste intacte dans GnuPG ou Kleopatra.

Format : PGP/MIME (le standard des clients mail), empreinte SHA-256. Clés RSA, Ed25519 (celles de GnuPG récent), ECDSA, DSA. Une clé expirée, révoquée, ou gardée seulement sur une carte à puce (YubiKey…) ne peut pas signer.

## Pièces jointes

Elles apparaissent sous les en-têtes du mail. Un clic **enregistre** la pièce jointe là où vous le choisissez ; **Tout enregistrer…** les met toutes dans un dossier. Quai Mail ne les ouvre jamais lui-même. Les fichiers qui peuvent lancer un programme (`.exe`, `.msi`, scripts, raccourcis, documents à macros…) sont signalés par une icône d'avertissement, et Quai Mail demande confirmation avant de les enregistrer.

Chaque pièce jointe enregistrée reçoit la **marque du web**, comme un fichier téléchargé avec un navigateur : Windows la fait vérifier par l'antivirus tout de suite, puis, quand vous l'ouvrez, SmartScreen contrôle les programmes et Office ouvre les documents en mode protégé. Si l'antivirus ou la stratégie de sécurité de Windows bloque le fichier, Quai Mail le retire et vous le dit. Sur un volume qui ne garde pas cette marque (clé USB en FAT32, certains partages réseau), le fichier est enregistré sans elle.

## Réglages

| Réglage | Effet |
|---|---|
| **Thème** | Selon Windows, Clair ou Sombre, appliqué tout de suite |
| **Bloquer les images distantes** | activé par défaut : les images hébergées sur Internet ne sont chargées que sur votre demande, l'expéditeur ne sait pas quand vous lisez son mail |
| **Rechercher les mises à jour** | activé par défaut : au démarrage puis toutes les six heures, Quai Mail demande à GitHub le numéro de la dernière version publiée |
| **Notifications des nouveaux mails** | activé par défaut : une notification de Windows quand un mail arrive et que Quai Mail n'est pas au premier plan |
| **Pastille des non lus sur l'icône** | activé par défaut : un rond rouge sur l'icône de la barre des tâches avec le nombre de mails non lus des boîtes de réception |
| **Aperçu du texte dans la liste** | activé par défaut : le début de chaque mail sous son objet, lu sans le marquer comme lu |
| **Annuler un envoi** | le délai pendant lequel un message envoyé peut être repris : 10 secondes par défaut, de 0 à 30 |
| **Prévenir des nouveaux mails quand Quai Mail est fermé** | activé par défaut : l'agent de notification (icônes cachées) prend le relais à la fermeture de Quai Mail ; coupé, il s'arrête et ne démarre plus avec Windows |
| **Lancer l'agent au démarrage de Windows** | l'agent démarre à l'ouverture de votre session (la même case que « Lancer avec Windows » dans le menu de son icône) |
| **Chercher les clés des mails signés** | activé par défaut : la clé inconnue d'un mail signé est demandée à keys.openpgp.org (empreinte seulement) ; coupé, le bandeau propose **Chercher** |
| **Vider le cache** | efface les dossiers, en-têtes et mails déjà lus gardés sur cet ordinateur (200 Mo au plus) ; tout est relu sur vos serveurs, rien n'est perdu |
| **Expéditeurs sûrs** | la liste des adresses et domaines lus sans le mode méfiant ; on en ajoute ici, et le bouton à droite d'une ligne la retire |
| **Expéditeurs bloqués**, **Règles de tri**, **Carnet d'adresses** | les listes décrites plus haut, à compléter ou à retirer ligne par ligne |
| **Sauvegarde des réglages** | **Sauvegarder…** écrit un fichier avec vos réglages, comptes, contacts, expéditeurs et règles ; **Restaurer…** le relit, sur un nouvel ordinateur par exemple, sans rien retirer de ce qui s'y trouve. Aucun mot de passe dans ce fichier : ils sont à ressaisir. Gardez-le pour vous, il contient des adresses |

Les réglages s'appliquent et s'enregistrent immédiatement, sans bouton « Enregistrer ». La version installée est affichée en bas des réglages.

## Mises à jour

Quand une nouvelle version est publiée, un bandeau l'annonce en haut de la fenêtre. **Mettre à jour** :

1. télécharge l'installateur (bouton **Annuler** pendant le téléchargement) et vérifie son empreinte SHA-256 : un fichier qui ne correspond pas à celui publié est supprimé sans être exécuté ;
2. si un brouillon est en cours, demande **« Garder ce brouillon ? »** :
   - **Garder** : il est enregistré sur cet ordinateur et rouvert juste après la mise à jour ;
   - **Supprimer** : il est effacé ;
   - **Annuler** : rien ne se passe, la mise à jour attend (déjà téléchargée) que vous ayez fini ;
3. ferme Quai Mail, installe la nouvelle version sans rien demander, puis relance Quai Mail **au même endroit** : même compte, même dossier, même mail ouvert, brouillon rouvert.

Avec la version portable (zip), le bouton ouvre la page de la version sur GitHub.

### Liens mail (« mailto: »)

Pour que les liens mail des pages web et des documents ouvrent Quai Mail : Paramètres de Windows, **Applications**, **Applications par défaut**, choisir **Quai Mail** pour **MAILTO** (Quai Mail ne se met jamais par défaut tout seul). Un lien ouvre alors un nouveau message prérempli dans la fenêtre de Quai Mail ; rien n'est envoyé sans **Envoyer**.

## Fermer Quai Mail avec un message en cours

Quai Mail pose la même question **« Garder ce brouillon ? »**, et prévient si des messages attendent encore dans la boîte d'envoi. Si l'enregistrement échoue (disque plein, dossier protégé), Quai Mail le dit et reste ouvert. Aucun mail n'est jamais envoyé sans que vous cliquiez sur **Envoyer**.

## Vos données

- Réglages : `%LOCALAPPDATA%\QuaiMail\settings.json` (thème, images distantes, mises à jour).
- Comptes : `%LOCALAPPDATA%\QuaiMail\accounts.json` (adresse, serveurs, identifiant ; **aucun mot de passe**). Mots de passe : coffre de Windows (Gestionnaire d'identification, « QuaiMail »).
- Cache : `%LOCALAPPDATA%\QuaiMail\cache\mail.db` (dossiers, en-têtes, mails déjà lus), effaçable à tout moment.
- Boîte d'envoi : `%LOCALAPPDATA%\QuaiMail\outbox`, un dossier par message en attente, effacé une fois parti.
- Affichage des mails : `%LOCALAPPDATA%\QuaiMail\webview`, effacé à chaque démarrage et fermeture (aucun cookie gardé).
- Expéditeurs sûrs et bloqués, carnet d'adresses, règles : `trusted-senders.json`, `blocked-senders.json`, `contacts.json` et `rules.json`, dans `%LOCALAPPDATA%\QuaiMail`.
- Clés OpenPGP importées : `%LOCALAPPDATA%\QuaiMail\pgp`, protégées par leur phrase de passe (jamais enregistrée).
- Brouillons : `%LOCALAPPDATA%\QuaiMail\drafts`, un fichier par brouillon (et ses pièces jointes copiées), effacé une fois le mail envoyé ou le brouillon supprimé.
- Journaux : `%LOCALAPPDATA%\QuaiMail\logs` (7 jours). Jamais de mot de passe, d'objet, de contenu ni d'adresse de correspondant.
- Mise à jour en cours : `%LOCALAPPDATA%\QuaiMail\updates` (installateur, effacé au démarrage suivant ; `reopen.txt`, l'état de la fenêtre à restaurer, effacé dès qu'il a servi).
- Désinstallation : depuis « Applications installées » de Windows. Elle propose aussi d'effacer vos comptes, mots de passe (coffre de Windows), brouillons, cache, réglages et journaux ; vos mails restent sur vos serveurs.

## Connexions

Quai Mail ne se connecte qu'aux serveurs mail de vos comptes, aux sites des images distantes d'un mail seulement quand vous demandez **Afficher les images**, à GitHub pour savoir s'il existe une nouvelle version (rien sur vous ni sur vos mails ; désactivable dans les **Réglages**), à keys.openpgp.org pour la clé inconnue d'un mail signé (son empreinte seulement ; désactivable dans les **Réglages**) au site de votre fournisseur au moment d'ajouter un compte, pour lire ses réglages publiés (seul le nom de domaine apparaît dans l'adresse demandée, jamais votre adresse mail), et au site d'une liste de diffusion quand vous confirmez **Se désabonner**. Aucune publicité, aucun pistage, aucun compte à créer.

## Limites actuelles

- **Gmail et Outlook.com** : pas encore de connexion par le navigateur (boutons grisés « à venir »). Gmail fonctionne avec un mot de passe d'application ; Outlook.com et Hotmail, pas encore.
- **Chiffrement** : Quai Mail signe et vérifie (PGP/MIME), mais ne chiffre ni ne déchiffre les mails. Ne sont pas vérifiées : les signatures « en ligne » (`BEGIN PGP SIGNED MESSAGE`), S/MIME, les clés jointes au mail ou annoncées par Autocrypt. Pas de clé sur carte à puce.
- **Quai Mail fermé**, l'agent prévient des nouveaux mails, mais les règles, les messages programmés et la boîte d'envoi attendent la prochaine ouverture.
- **Réception en direct** : la boîte de réception seulement ; les autres dossiers sont relus toutes les 5 minutes.
- **Mise en forme** : ni couleurs, ni polices, ni tableaux. Une réponse cite le mail d'origine en texte.
- **Agenda** : les invitations se lisent et reçoivent une réponse, mais rien n'est inscrit dans un agenda.
- **Mode méfiant** : aucune liste noire en ligne n'est consultée, tout se décide dans le mail lui-même ; le filtre de votre fournisseur reste la première barrière. Les images d'un expéditeur s'autorisent en le déclarant sûr (pas de réglage « images seulement »).

Affichage : le moteur WebView2 de Microsoft (déjà présent sur Windows 11 et la plupart des Windows 10) est nécessaire. S'il manque, Quai Mail le dit et donne le lien officiel.
