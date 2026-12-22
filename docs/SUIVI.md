# Suivi de la mission « terminer Quai Mail »

Mission : [`MISSION.md`](../MISSION.md). Branche : `travail/finition`. À relire en premier après un résumé de contexte ou une reprise.

**Légende** : `[x]` fait (tests de la logique compris) · `[ ]` à faire · `[!]` bloqué après 3 essais, raison notée.
Ce qui touche à l'interface Windows n'est jamais « vérifié » ici : voir [`A-TESTER.md`](A-TESTER.md).

## Point de départ

- 22/12/2026, `main` = `09149cf` (0.14.0) : 406 tests, 402 réussis, 0 échec, 4 ignorés sous Linux (3 du registre Windows, 1 en direct sur l'API GitHub). CI vert.

## Lot 1 : les 9 bugs

- [x] 1.1 Pièces jointes envoyées « dans le corps » (PDF, photos) invisibles
- [x] 1.2 Répondre à un mail envoyé par soi-même : « À » vide
- [x] 1.3 Cliquer sur un mail pendant la rédaction le marque lu alors qu'il reste caché
- [x] 1.4 F5 / Actualiser ne relit pas la liste affichée
- [x] 1.5 La recherche montre des mails supprimés depuis un autre appareil
- [x] 1.6 Mail chiffré reçu : page blanche
- [x] 1.7 Faux mail venant de sa propre adresse jugé sûr sans aucun résultat d'authentification
- [x] 1.8 Serveurs sans UIDPLUS : brouillons empilés, mail supprimé définitivement encore dans la liste
- [x] 1.9 Serveurs qui n'annoncent pas le rôle des dossiers

Preuve, rejouée à la fin de la mission dans une copie à part : les tests du commit de chaque bug, contre le code d'avant puis contre le code corrigé. Pour 1.3, 1.5, 1.6 et 1.7, les tests utilisent des fonctions créées par la correction : le « avant » est obtenu en neutralisant seulement les lignes qui changent le comportement.

| Bug | Commit | Échecs avant | Échecs après |
|---|---|---|---|
| 1.1 | `f933f29` | 4 sur 5 | 0 |
| 1.2 | `38d5917` | 2 sur 2 | 0 |
| 1.3 | `87c36b1` | 2 sur 3 | 0 |
| 1.4 | `c69c9e1` | 3 sur 3 | 0 |
| 1.5 | `9161cca` | 3 sur 4 | 0 |
| 1.6 | `f867a3e` | 3 sur 3 | 0 |
| 1.7 | `55eb995` | 4 sur 17 | 0 |
| 1.8 | `861200e` | 4 sur 4 | 0 |
| 1.9 | `ae36f15` | 2 sur 18 | 0 |

## Lot 2 : l'essentiel

- [x] 2.1 Modifier un compte
- [x] 2.2 Liste des brouillons et reprise (locaux et dossier Brouillons)
- [x] 2.3 Synchronisation lu / supprimé / étoile et actualisation des autres dossiers

## Lot 3 : finir le reste

- [x] 3.1 Relire hors connexion un mail déjà lu
- [x] 3.2 Boîte d'envoi en attente
- [x] 3.3 Recherche : filtres date, expéditeur, pièce jointe
- [x] 3.4 Recherche serveur sur plusieurs dossiers et depuis la boîte unifiée
- [x] 3.5 Notifications : ouvrir le bon mail
- [x] 3.6 Notifications : boutons « Répondre » et « Marquer lu »
- [x] 3.7 Étoile depuis la liste, avec filtre et action sur la sélection
- [x] 3.8 Transfert qui garde la mise en forme et les images
- [x] 3.9 « Tout enregistrer » pour les pièces jointes
- [x] 3.10 Ajouter un expéditeur sûr depuis les Réglages
- [x] 3.11 Liens `mailto:` ouverts dans la rédaction de Quai Mail
- [x] 3.12 Vérification des mises à jour aussi pendant l'utilisation
- [x] 3.13 Taille et position de la fenêtre mémorisées
- [x] 3.14 Volets redimensionnables

## Lot 4 : confort du quotidien

- [x] 4.1 Signature de texte
- [x] 4.2 Carnet d'adresses et autocomplétion
- [x] 4.3 Boutons Archiver et Indésirable
- [x] 4.4 Trombone et aperçu dans la liste
- [x] 4.5 Alertes « objet vide » et « pièce jointe oubliée »
- [x] 4.6 Annulation d'envoi
- [x] 4.7 Raccourcis répondre / transférer

## Lot 5 : le reste

Écrire
- [x] 5.1 Gras, listes, images
- [x] 5.2 Glisser-déposer (pièces jointes)
- [x] 5.3 Envoi programmé
- [x] 5.4 Alias

Lire
- [x] 5.5 Conversations groupées
- [x] 5.6 Tri
- [x] 5.7 Marque répondu / transféré
- [x] 5.8 Impression
- [x] 5.9 Export .eml
- [x] 5.10 En-têtes complets
- [x] 5.11 Recherche dans le mail
- [x] 5.12 Taille du texte
- [x] 5.13 Désabonnement en un clic (jamais automatique)
- [x] 5.14 Invitations d'agenda
- [x] 5.15 Fenêtre séparée

Ranger
- [x] 5.16 Créer, renommer, supprimer un dossier
- [x] 5.17 Vider la corbeille
- [x] 5.18 Tout marquer lu
- [x] 5.19 Glisser vers un dossier
- [x] 5.20 Règles de tri
- [x] 5.21 Blocage d'expéditeur
- [x] 5.22 Annuler suppression ou déplacement

Général et docs
- [x] 5.23 Sauvegarde des réglages (sans mots de passe)
- [x] 5.24 README et guide à jour
- [x] 5.25 Numéro de version

## État du CI

| Lot | Commit | Run | Résultat |
|---|---|---|---|
| 1 | `c6764d6` | [51055974197](https://github.com/memton80/quai-mail/actions/runs/51055974197) (push), [51056179628](https://github.com/memton80/quai-mail/actions/runs/51056179628) (PR) | vert |
| 2 | `96b3872` | [51058256842](https://github.com/memton80/quai-mail/actions/runs/51058256842) (push), [51058266078](https://github.com/memton80/quai-mail/actions/runs/51058266078) (PR) | vert |
| 3 | `f233968` | [51066881386](https://github.com/memton80/quai-mail/actions/runs/51066881386) (push) | rouge : arrêt de Quai Mail en fermant sa fenêtre, corrigé (`3a8e139`) et vert au lot 4 |
| 4 | `58176e5` | [51069059159](https://github.com/memton80/quai-mail/actions/runs/51069059159) (push) | vert |
| 5 | `1a50b13` | [51089482792](https://github.com/memton80/quai-mail/actions/runs/51089482792) (push), [51089503127](https://github.com/memton80/quai-mail/actions/runs/51089503127) (PR) | vert ; les derniers commits sont vérifiés sur la [pull request](https://github.com/memton80/quai-mail/pull/1/checks) |

La vérification de sécurité CodeQL de la pull request, que je ne suivais pas jusque-là, a signalé au lot 5 l'identifiant interne d'un compte écrit dans le journal quand on le retire (ligne présente depuis la 0.4.0, sans adresse ni mot de passe). Il n'y est plus écrit.

## Décisions

Choix faits seul, l'option la plus sûre et la plus simple à chaque fois (les choix techniques durables vont aussi dans [`DECISIONS.md`](DECISIONS.md)).

- Branche : `travail/finition`, demandée par la mission, à la place de la branche de session imposée par défaut à l'outil. Rien n'est poussé ailleurs.
- 1.1 : le texte placé après une pièce jointe « dans le corps » (Apple Mail) est montré aussi ; il était perdu de la même façon que la pièce jointe.
- 1.3 : cliquer sur un mail pendant la rédaction l'affiche vraiment ; le message en cours passe « de côté » (enregistré aussitôt, bandeau « Reprendre »). Plus sûr que d'ignorer le clic, et rien n'est jamais fermé.
- 1.5 : deux corrections : la page relue nettoie le cache, et les résultats d'une recherche sont confirmés auprès des serveurs joignables.
- 1.6 : un mail signé S/MIME « opaque » (texte enfermé dans la signature) donnait aussi une page blanche : expliqué de la même façon.
- 1.7 : le test existant `Mails_from_the_account_itself_are_trusted…` supposait qu'un mail à sa propre adresse est sûr **sans** résultat d'authentification, c'est-à-dire le bug : son mail porte maintenant une réussite DMARC, et sept tests nouveaux couvrent l'absence de résultat, un résultat d'un autre domaine et une réussite écrite par l'expéditeur. Pour les expéditeurs de la liste (choix explicite de l'utilisateur), la règle d'avant reste : seul un échec suspend la confiance.
- 1.8 : sans UIDPLUS, `EXPUNGE` (général) n'est demandé que si tous les mails marqués supprimés du dossier l'ont été par Quai Mail ; sinon ils restent marqués et cachés jusqu'à la fois suivante. Aucun mail d'un autre logiciel n'est purgé ni démarqué.
- 1.9 : le rôle n'est deviné que pour un dossier à la racine (ou juste sous INBOX / [Gmail]) : « Clients/Corbeille » reste un dossier ordinaire.
- 2.1 : l'adresse d'un compte ne se change pas (c'est un autre compte) ; nom affiché, mot de passe, identifiant et serveurs oui, vérifiés par une connexion avant d'être enregistrés. Autre serveur de réception ou autre identifiant : le cache de l'ancienne boîte est oublié et relu (il se reconstruit, rien n'est perdu).
- 2.2 : un brouillon écrit ailleurs (webmail, téléphone) est copié sur cet ordinateur dès qu'on le reprend ; sa copie du serveur est ensuite remplacée comme celle d'un brouillon d'ici. Supprimer un brouillon gardé demande toujours confirmation.
- 2.3 : en direct pour la boîte de réception (le serveur l'annonce), toutes les 5 minutes et au retour au premier plan pour les autres dossiers. Les 500 mails les plus récents de chaque dossier du cache sont comparés : au-delà, un mail ancien est vérifié quand on l'affiche ou qu'on le cherche.
- 3.1 : les mails ouverts sont gardés entiers dans le cache (10 Mo par mail, 200 Mo en tout), que « Vider le cache » efface. Marquer « lu » à l'ouverture échoue en silence sans connexion : le mail reste non lu, rien n'est caché.
- 3.2 : passe dans la boîte d'envoi seulement si le serveur n'a **pas pu être joint** ; une coupure pendant la remise ne renvoie jamais toute seule (risque de doublon). Les messages en attente partent quand Quai Mail est ouvert ; l'agent de notification n'envoie rien (10 Mo de mémoire, et rien ne doit partir sans fenêtre).
- 3.3 : aucun serveur IMAP ne sait chercher « avec pièce jointe » : les 2000 mails les plus récents qui répondent aux autres critères sont examinés.
- 3.4 : la recherche sur le serveur reste un geste (« Chercher aussi sur le serveur ») : la recherche locale est immédiate, et parcourir tous les dossiers peut prendre du temps.
- 3.6 : les boutons sont sur les notifications de Quai Mail ouvert. L'agent (Quai Mail fermé) utilise les bulles de Windows, sans boutons possibles : un clic y ouvre le bon mail.
- 3.8 : la mise en forme d'un transfert est jointe sous le texte sans être modifiable ; « Le mettre dans le texte » la remplace par du texte. Les réponses gardent la citation en texte.
- 3.11 : pas de question avant d'ouvrir la rédaction sur un lien `mailto:` : l'adresse réelle s'y voit, et rien ne part sans Envoyer.
- 3.12 : toutes les six heures ; un bandeau fermé ne revient que pour une version encore plus récente.
- Bug trouvé en chemin (hors des 9) : les champs de texte de Windows séparent les lignes par un simple retour chariot, qui partait tel quel dans les mails. Corrigé, avec un test qui échouait avant.
- 4.1 : une signature par compte, au-dessus de la citation, précédée de « -- » comme le veut l'usage. Un message qui ne contient qu'elle compte comme vide (pas de « Garder ce brouillon ? »).
- 4.2 : le carnet retient les adresses à qui l'on écrit (désactivable) ; les expéditeurs déjà reçus sont proposés en complément, sauf les adresses automatiques (« noreply »…) et les indésirables. Il ne quitte pas l'ordinateur.
- 4.3 : pas de dossier Archives (ou Indésirables) sur le serveur : sa création est proposée, jamais faite d'office. Chez Gmail, archiver va dans « Tous les messages », comme sur leur site.
- 4.4 : aperçu et trombone sont lus après la liste ; l'aperçu se coupe dans les Réglages.
- 4.6 : 10 secondes d'origine, réglable de 0 à 30. Fermer Quai Mail pendant ce délai envoie tout de suite : l'utilisateur a déjà cliqué sur Envoyer.
- 4.7 : `Ctrl+R`, `Ctrl+Maj+R`, `Ctrl+L` (`Ctrl+F` reste la recherche). Envoyer n'a volontairement pas de raccourci (règle du projet).

- 5.1 : gras, italique, souligné, listes et images, rien de plus : l'écran ne montre que ce qui partira (un texte collé perd ses polices et couleurs). Sans mise en forme, le message reste en texte brut. Les réponses citent toujours en texte.
- 5.3 : un message programmé part si Quai Mail est ouvert, sinon à sa prochaine ouverture ; il le dit au moment de programmer et à la fermeture. L'agent n'envoie rien.
- 5.4 : un alias est une adresse de plus du même compte (même serveur, même boîte) ; la réponse part de l'adresse à laquelle on a écrit.
- 5.5 : conversations reconnues par les identifiants des mails, jamais par l'objet (deux « Facture » ne se mélangent pas) ; coupées d'origine, et seulement dans le dossier affiché.
- 5.6 : tri fait sur l'ordinateur, sur les 2 000 mails les plus récents : Gmail et Outlook.com n'offrent pas le tri par le serveur.
- 5.7 : la marque « répondu » ou « transféré » est posée quand le message part vraiment, pas à l'ouverture de la réponse.
- 5.8 : impression par la boîte de Windows, sur la page déjà affichée (mêmes interdits qu'à l'écran).
- 5.11 : `F3` pour chercher dans le mail ; `Ctrl+F` reste la recherche dans tous les mails.
- 5.13 : le désabonnement en un clic contacte un site qui n'est pas dans la liste des connexions de `CLAUDE.md`. Il est donc toujours confirmé, réservé aux expéditeurs authentifiés et aux sites publics en HTTPS, sans autre information envoyée. Sinon : la page dans le navigateur, ou un mail que l'utilisateur envoie.
- 5.14 : la réponse à une invitation passe par la rédaction, et ne part qu'avec Envoyer (règle du projet).
- 5.16 : les dossiers particuliers (Envoyés, Corbeille…) ne se renomment ni ne se suppriment ; les mails d'un dossier supprimé vont d'abord dans la corbeille ; un dossier qui a des sous-dossiers est refusé.
- 5.17 : seuls les mails comptés dans la question sont supprimés, pas ceux arrivés entre-temps.
- 5.19 : un dossier de l'Explorateur déposé sur un message est refusé (il faudrait le compresser sans le demander).
- 5.20 et 5.21 : règles et blocage s'appliquent sur l'ordinateur, Quai Mail ouvert, et rattrapent à l'ouverture ce qui est arrivé depuis. Aucune règle ne supprime ; les mails déjà là ne bougent pas. L'agent ne notifie pas les expéditeurs bloqués.
- 5.22 : seul le dernier déplacement s'annule.
- 5.23 : la sauvegarde ne contient aucun mot de passe. Restaurer ajoute ce qui manque et ne retire rien.
- 5.25 : 0.15.0, une seule version pour toute la mission.

### Bugs trouvés en chemin (hors des 9)

- Retours à la ligne perdus dans les mails envoyés (lot 4, plus haut).
- La feuille de style des mails (`mail.css`) n'était **jamais appliquée**, depuis les premières versions : mails en Times, citations sans barre. Trouvé en regardant les captures du CI ; le test de fumée le vérifie maintenant.
- Deux mails affichés coup sur coup (flèche bas maintenue) pouvaient faire demander « Ouvrir ce lien ? » avec une adresse interne de Quai Mail. C'était déjà le cas en 0.14.
- L'état du brouillon, dans un volet étroit, repoussait toute la rédaction vers le bas.
- Les aperçus de la liste ne revenaient pas après « Vider le cache », ni pour les mails anciens quand on revenait dans leur dossier (défauts de mon point 4.4).
- Une image placée dans un message réservait sa place sans se dessiner (défaut de mon point 5.1), trouvé sur les captures du CI ; le test de fumée compte maintenant ses pixels.
- « En-têtes complets » n'affichait que la première ligne, et la fermeture de la fenêtre arrêtait Quai Mail en erreur (défauts de mes points 5.10 et 3.14), trouvés par le test de fumée avant toute livraison.
- En thème sombre, un mail dont l'auteur a choisi un texte noir sans choisir de fond était illisible (déjà en 0.14). Corrigé à la demande d'Alexandre : un mail qui choisit ses couleurs reste sur fond clair, les autres suivent le thème.

## Dépendances ajoutées

- **Ical.Net 5.2.4** (MIT ; tire NodaTime 3.2.2, Apache-2.0), pour les invitations d'agenda (5.14) : le format iCalendar a ses propres règles de lignes repliées, d'échappement, de fuseaux horaires (dont ceux d'Outlook) et de répétitions. Règle n°1 du projet : ne pas le réécrire. Utilisée par l'application seulement ; l'agent n'en charge rien.

## Hors périmètre (à lister à la fin, pas à faire)

- Activation OAuth Google / Microsoft (inscription d'Alexandre, `docs/OAUTH.md`)
- Signature de l'installateur
- Chiffrement OpenPGP et S/MIME
- POP3 / Exchange
- Traduction
