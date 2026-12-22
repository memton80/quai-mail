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
