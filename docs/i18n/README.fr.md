<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Mettez en pilote automatique les tâches répétitives de votre PC**

Lancez vos applications automatiquement à l'ouverture de session · rappels programmés · une seule pression pour exécuter toute une routine

**[⬇ Télécharger pour Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **Français** · [Italiano](README.it.md) · [Nederlands](README.nl.md) · [Português](README.pt.md) · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Liste de démarrage de Clockwork avec des références aux actions partagées](../../assets/screenshot.png)

## Ce qu'il fait

- 🚀 **Liste de démarrage** — ouvre vos applications de tous les jours dans l'ordre à l'ouverture de session, avec délai, condition de jour et style de fenêtre par étape ; ferme, met au premier plan ou coupe le son en chemin. Les étapes peuvent aussi dépendre de l'état de la machine : seulement si une application tourne (ou pas), seulement sur secteur ou seulement sur batterie, seulement si un fichier ou un dossier existe.
- ⏰ **Tâches planifiées** — Planifiez des rappels ou exécutez une action partagée ou une action modifiable enregistrée avec la tâche. Les mêmes choix sont disponibles après **Oui**. Déclenchez à une heure ou lors d’un événement : déverrouillage, réveil ou inactivité. Les nouvelles tâches ne s’exécutent qu’une fois par défaut. Les rappels rapides de la zone de notification proposent 5 à 60 minutes.
- 🎛️ **Actions** — la liste principale affiche les définitions partagées de la bibliothèque. Créez, modifiez ou copiez des actions composées, ou combinez-les par référence. Panneaux, raccourcis, démarrage et tâches planifiées utilisent le même moteur ; l’affichage dans le menu de notification ajoute une entrée distincte. Variables, liaisons de paramètres, If/Else et boucles assurent le flux de données. Modèles inclus.
- 🧹 **Éléments de démarrage du système** — tout ce qui démarre automatiquement sur votre PC, dans une seule liste : désactivez ce dont vous n'avez pas besoin (désactivé, pas supprimé) ou récupérez-le dans votre propre liste.
- 🔌 **Ports** — chaque port TCP en écoute, avec le processus qui l'occupe et le projet d'où il vient : double-cliquez sur une ligne pour ouvrir `localhost:3000` dans le navigateur, clic droit pour libérer le port, ce qui termine tous les processus qui l'occupent et leurs processus enfants. Par défaut, seuls apparaissent les services lancés depuis vos propres répertoires de projet : le serveur de dev oublié n'est plus enseveli sous les applis de chat et les services système.
- ⚡ **Panneau rapide** — un raccourci (par défaut `Ctrl+Alt+Space`) ouvre une grille de tuiles là où se trouve déjà votre souris : vos propres actions, plus relancer la liste, arrêter, ne pas déranger et ouvrir la fenêtre. Cliquez une tuile, ou atteignez-la aux flèches et appuyez sur Entrée ; **Échap** ou un clic ailleurs la referme. Il figure aussi dans le menu de la zone de notification : effacer le raccourci désactive le raccourci, pas la fonction. Plutôt souris ? Activez **maintenir le bouton central** et il s'ouvre sans toucher au clavier ; le clic central normal continue de fonctionner. Les pages du panneau, c’est vous qui les créez et les rangez dans le gestionnaire de panneaux, et chaque tuile d’une page est une seule opération : verrouiller l’écran, couper le son, lancer une app, ouvrir une URL et « exécuter un groupe entier » se côtoient ainsi. Quand les pages se multiplient, classez-les : **la rangée du haut choisit une catégorie, la colonne de gauche liste les pages de cette catégorie**, et les deux se réordonnent par glisser-déposer ; sans catégorie, tout se retrouve dans *Sans catégorie* et la rangée des catégories n’apparaît même pas. Vous ne l'utilisez pas du tout ? **Paramètres → Utiliser le panneau rapide** désactive la fonction elle-même, raccourci et bouton central compris.
- 🖱️ **Gestes de la souris** — formes partagées à huit directions liées aux actions de la bibliothèque, globalement ou par programme. Dessinez, associez puis enregistrez. Une règle peut remplacer ou bloquer l’héritage ; sa suppression le rétablit. Interrupteur désactivé par défaut ; styles, exclusions et état d’écoute disponibles. Attendez environ 0,2 s avant de faire glisser avec le bouton droit.

> **Arrêtez à tout moment** — le bouton d'arrêt à droite de la barre d'onglets (visible uniquement pendant une exécution), zone de notification → **Arrêter les actions en cours**, ou le raccourci d'arrêt d'urgence global (par défaut `Ctrl+Alt+Q`). Les longues attentes sont coupées court, pas subies.

## Prérequis

| Aspect | Détail |
| --- | --- |
| **Système** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Installation** | Installateur x64 ou ZIP portable pour x64 et ARM64 |
| **Droits admin** | Uniquement pour « Lancer à la connexion » et pour les étapes que vous marquez **exécuter en administrateur** |
| **Vos réglages** | `clockwork.settings.json` + `clockwork.actions.json` à côté de l'exe (ou `%APPDATA%\Clockwork\` si ce dossier était en lecture seule au premier lancement ; ensuite elle reste où elle est) — rien ne quitte la machine |
| **Interface** | 18 langues et un thème clair / sombre. La langue suit Windows au premier lancement ; le thème démarre en sombre et peut suivre Windows |

**Limites.** Pour mettre à jour une copie installée, lancez le nouvel installateur. Pour la version portable, quittez Clockwork et remplacez son exécutable. Clockwork peut télécharger la mise à jour portable (désactivé par défaut ; cochez **Rechercher les mises à jour au démarrage** dans **Paramètres**). Les lanceurs en bac à sable bloquent l'envoi de touches, les actions de souris, les actions de fenêtre, activer-si-déjà-lancé et le volume (vous recevez un avertissement clair ; le simple « lancer un programme » fonctionne toujours). Le remappage de touches et l'expansion de texte restent hors périmètre — c'est le travail d'AutoHotkey.

## Prise en main

1. Choisissez le paquet adapté parmi les fichiers de la version sur [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<version>-setup.exe`** — Installe Clockwork pour l’utilisateur actuel sur x64 et inclut le runtime .NET.
   - **`Clockwork-<version>-win-{x64,arm64}.zip`** — Le runtime est inclus. Téléchargez le ZIP de votre architecture et décompressez-le.
   - **`Clockwork-<version>-win-{x64,arm64}-needs-dotnet10.zip`** — ZIP compact. Installez d’abord le [runtime de bureau .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) correspondant à votre architecture.
2. Double-cliquez pour ouvrir les paramètres. Les exemples de rappels et l’interrupteur général des gestes de souris sont désactivés au départ. Créez des actions dans la bibliothèque ou à partir de modèles, puis configurez leurs entrées.
3. Pour le lancer à chaque démarrage : dans l'onglet **Paramètres**, cochez **Lancer à la connexion** (enregistre une tâche planifiée avec droits d'administrateur, donc pas de déluge d'invites UAC au démarrage).

Il reste ensuite dans la barre d'état système : double-cliquez sur l'icône pour ouvrir la fenêtre, et le bouton de fermeture ne fait que la masquer à nouveau. Pour quitter vraiment, utilisez **Quitter** dans le clic droit de la barre.

> [!IMPORTANT]
> **L'exe n'est pas signé**, donc SmartScreen affiche « Windows a protégé votre ordinateur » au premier lancement — cliquez sur **Informations complémentaires → Exécuter quand même**. Un antivirus peut aussi réagir : écrire des clés Run du registre et des tâches planifiées, c'est exactement le travail d'un gestionnaire de démarrage — et aussi ce que fait un logiciel malveillant ; de l'extérieur, rien ne les distingue. Si vous préférez ne pas l'accepter sur parole, [compilez-le vous-même](../../CONTRIBUTING.md) — même résultat, votre propre binaire. Chaque release inclut aussi un `SHA256SUMS.txt` et une attestation de build GitHub : `gh attestation verify <fichier> -R rockbenben/Clockwork` prouve que le téléchargement a été compilé par la CI de ce dépôt, pas sur l'ordinateur de quelqu'un.

**Guide complet** — chaque champ, chaque cas limite : [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Astuces

- **Modifier les actions enregistrées** depuis la page des actions. Un rappel utilise une définition partagée ou un contenu privé.
- **Réordonner les lignes par glisser-déposer.** Les commandes de l’éditeur composé déplacent les étapes et les blocs.
- **Tester le brouillon avant d’enregistrer.** Enregistrer la bibliothèque publie la définition pour ses entrées partagées.
- **Dupliquer crée un contenu indépendant.** Les références du panneau, des raccourcis, du démarrage et des gestes se retirent séparément ; les dépendances sont affichées avant la suppression.
- Double-cliquer sur `Clockwork.exe` ouvre seulement la fenêtre ; cela **n'**exécute **pas** à nouveau la liste de démarrage. Pour cela, utilisez **Relancer la liste de démarrage** de la barre d'état système. — il demande d'abord et affiche ce que cette exécution va refaire.

## À propos du 365 Open Source Plan

Projet **#020** du [365 Open Source Plan](https://github.com/rockbenben/365opensource) — une personne + l'IA, plus de 300 projets open source en un an.

[Proposez votre idée →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
