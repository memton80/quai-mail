<p align="center">
  <img src="docs/images/logo.png" width="96" alt="Logo de Quai Mail">
</p>

<h1 align="center">Quai Mail</h1>

<p align="center">
  <b>Lire et écrire vos mails, simplement, dans une vraie application Windows.</b><br>
  Un client mail de base, gratuit, pensé pour Windows 11. De la même famille que <a href="https://github.com/memton80/quai-ssh">Quai</a> et <a href="https://github.com/memton80/quai-pdf">Quai PDF</a>.
</p>

<p align="center">
  <a href="https://github.com/memton80/quai-mail/releases/latest"><b>Télécharger Quai Mail pour Windows</b></a>
  · Gratuit · Sans compte · Sans publicité
</p>

> **Version 0.15.** Quai Mail lit, écrit, range et cherche vos mails, avec ou sans connexion. À venir : Gmail et Outlook.com par leur page de connexion officielle. En attendant, Gmail, Yahoo et iCloud fonctionnent avec un mot de passe d'application ; Outlook.com et Hotmail, pas encore.

## Ce que fait Quai Mail

- **Vos comptes** IMAP / SMTP, autant que vous voulez : réglages trouvés tout seuls, boîte de réception commune, alias et signature par compte. Mots de passe dans le coffre de Windows.
- **Lire** : nouveaux mails en direct et notifications, conversations groupées, tri, filtres, recherche dans tous les dossiers, mails déjà lus disponibles hors connexion, impression, fenêtre séparée, invitations d'agenda.
- **Lire sans risque** : le corps des mails est affiché par un WebView2 **verrouillé** (pas de JavaScript, images distantes bloquées, aucun lien suivi sans votre accord). Les expéditeurs que vous ne connaissez pas sont lus en **mode méfiant** : adresse usurpée, domaine sosie ou lien trompeur signalés, sans rien envoyer sur Internet. Les pièces jointes sont vérifiées par l'antivirus et SmartScreen de Windows.
- **Écrire** : gras, listes et images, carnet d'adresses, pièces jointes par glisser-déposer, envoi programmé, quelques secondes pour annuler un envoi, brouillons jamais perdus. Rien ne part sans un clic sur **Envoyer**.
- **Ranger** : dossiers, archives, étoiles, règles de tri, expéditeurs bloqués, et un bouton **Annuler** après une suppression ou un déplacement.
- **Signer** vos mails avec OpenPGP (votre clé GnuPG ou Kleopatra, copiée en un clic) et vérifier ceux que vous recevez.
- **Aucune publicité, aucun pistage, aucun compte à créer.** Le détail des connexions est dans [le guide](docs/GUIDE.md#connexions).

## Toujours à jour, en un clic

Comme Quai : quand une nouvelle version sort, un bandeau la propose. Un clic sur **Mettre à jour** la télécharge, vérifie qu'elle est bien celle publiée, l'installe, puis Quai Mail redémarre tout seul au même endroit (il propose d'abord de garder votre brouillon en cours).

## Installer Quai Mail

1. Téléchargez **`QuaiMail-Setup-x64.exe`** depuis la [dernière version](https://github.com/memton80/quai-mail/releases/latest) (ou `QuaiMail-Setup-arm64.exe` pour un PC Snapdragon / ARM).
2. Lancez-le : pas besoin d'être administrateur, tout est inclus.

> Au premier lancement, Windows peut afficher « Windows a protégé votre ordinateur » : Quai Mail est un projet indépendant et ses fichiers ne sont pas encore signés. Cliquez sur **Informations complémentaires**, puis **Exécuter quand même**.

Fonctionne sur Windows 10 et Windows 11. Une version portable (zip, sans installation) est aussi proposée.

## En savoir plus

- [Le guide](docs/GUIDE.md) : tout ce que sait faire Quai Mail, les raccourcis, les réglages, où sont vos données, les limites actuelles.
- [Pour les développeurs](docs/DEVELOPPEMENT.md) : organisation du code, tests, compilation, publication.
- [Consignes du projet](CLAUDE.md) · [Décisions techniques](docs/DECISIONS.md) · [Mission de départ](docs/PROMPT-CLAUDE-CODE.md)
- Une idée, un bug ? [Ouvrez un ticket](https://github.com/memton80/quai-mail/issues).

Quai Mail est gratuit et open source, sous licence MIT.
