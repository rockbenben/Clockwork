<div align="center">

<img src="../../assets/logo-256.png" width="112" alt="Clockwork">

# Clockwork

**Coloque as tarefas repetitivas do seu PC no piloto automático**

Abra seus apps automaticamente ao entrar · lembretes com hora marcada · um toque para executar uma rotina inteira

**[⬇ Baixar para Windows](https://github.com/rockbenben/Clockwork/releases/latest)**

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](../../LICENSE) [![365 Open Source Plan #020](https://img.shields.io/badge/365%20Open%20Source%20Plan-%23020-3466b2)](https://github.com/rockbenben/365opensource)

</div>

<div align="center">

[English](../../README.md) · [简体中文](../../README.zh.md) · [繁體中文](README.zh-Hant.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Nederlands](README.nl.md) · **Português** · [Русский](README.ru.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [ไทย](README.th.md) · [Bahasa Indonesia](README.id.md) · [हिन्दी](README.hi.md) · [العربية](README.ar.md)

</div>

![Lista de arranque do Clockwork com referências a ações partilhadas](../../assets/screenshot.png)

## O que ele faz

- 🚀 **Lista de inicialização** — abre em ordem os apps do dia a dia ao entrar, com atraso, condição de dia e estilo de janela por etapa; fecha, foca ou silencia coisas pelo caminho. Os passos também podem depender do que a máquina está a fazer: só enquanto uma aplicação corre (ou não), só na corrente ou só com bateria, só se um ficheiro ou pasta existir.
- ⏰ **Tarefas agendadas** — Agende lembretes ou execute uma ação partilhada ou uma ação editável guardada com a tarefa. As mesmas opções estão disponíveis após **Sim**. Use uma hora ou eventos como desbloqueio, retoma ou inatividade; as tarefas novas são executadas uma vez por predefinição. Os lembretes rápidos da bandeja oferecem 5–60 minutos.
- 🎛️ **Ações** — a lista principal mostra definições partilhadas da biblioteca. Crie, edite ou copie ações compostas, ou combine-as por referência. Painéis, atalhos, arranque e tarefas agendadas usam o mesmo motor; mostrar no menu da bandeja adiciona uma entrada independente. Variáveis, associações de parâmetros, If/Else e ciclos formam o fluxo de dados. Inclui modelos.
- 🧹 **Itens de inicialização do sistema** — tudo o que inicia sozinho no seu PC, em uma lista: desligue o que não precisa (desativado, não excluído) ou assuma para a sua própria lista de inicialização.
- 🔌 **Portas** — cada porta TCP em escuta, ao lado do processo que a ocupa e do projeto de onde veio: clique duas vezes em uma linha para abrir `localhost:3000` no navegador e, com o botão direito, libere a porta, encerrando todos os processos que a ocupam junto com seus processos filhos. Por padrão aparecem apenas os serviços iniciados a partir dos seus próprios diretórios de projeto, então o dev server que você esqueceu de fechar não fica enterrado sob apps de chat e serviços do sistema.
- ⚡ **Painel rápido** — uma tecla (por omissão `Ctrl+Alt+Space`) abre uma grelha de blocos onde o cursor já está: as suas próprias ações, mais reexecutar a lista, parar, não incomodar e abrir a janela. Clique num bloco, ou chegue a ele com as setas e prima Enter; **Esc** ou um clique fora fecha-o. Também está no menu da área de notificação, por isso apagar a tecla desliga o atalho, não a funcionalidade. Prefere o mouse? Ative **manter o botão do meio pressionado** e abre sem tocar no teclado; o clique do meio normal continua a funcionar. As páginas do painel é você quem cria e organiza no gerenciador de painéis, e cada bloco de uma página é uma única operação: bloquear a tela, silenciar, abrir um app, abrir uma URL e «executar um grupo inteiro» ficam assim lado a lado. Quando as páginas se acumularem, agrupe-as: **a linha de cima escolhe uma categoria e a coluna da esquerda lista as páginas dessa categoria**; ambas se reordenam arrastando. Sem categorias, fica tudo em *Sem categoria* e a linha de categorias nem chega a aparecer. Não usa nada disso? **Configurações → Usar o painel rápido** desliga o recurso em si, atalho e botão do meio juntos.
- 🖱️ **Gestos do rato** — formas partilhadas de oito direções referenciam ações da biblioteca em cenas globais ou de programa. Desenhe, associe e guarde. As regras podem substituir ou bloquear a herança; eliminá-las restaura-a. Interruptor inicialmente desligado; estilos, exclusões e estado de escuta disponíveis. Aguarde cerca de 0,2 s antes de arrastar com o botão direito.

> **Pare quando quiser** — o botão de parada à direita da barra de abas (só aparece enquanto algo está rodando), bandeja → **Parar ações em execução**, ou a tecla de pânico global (padrão `Ctrl+Alt+Q`). Esperas longas são cortadas, não aguardadas.

## Requisitos

| Aspecto | Detalhe |
| --- | --- |
| **Sistema** | Windows 10/11 (x64) · Windows 11 (ARM64) |
| **Instalação** | Instalador x64 ou ZIP portátil para x64 e ARM64 |
| **Administrador** | Só para «Iniciar com o sistema» e para as etapas que você marcar como **executar como administrador** |
| **Suas configurações** | `clockwork.settings.json` + `clockwork.actions.json` ao lado do exe (ou `%APPDATA%\Clockwork\` se essa pasta estivesse somente leitura no primeiro uso; depois fica onde ficou) — nada sai da máquina |
| **Interface** | 18 idiomas e tema claro / escuro. O idioma segue o Windows no primeiro uso; o tema começa escuro e pode seguir o Windows |

**Limites.** Para atualizar a cópia instalada, execute o novo instalador. Para a versão portátil, feche o Clockwork e substitua o executável. O Clockwork pode baixar a atualização portátil (desativado por padrão; marque **Procurar atualizações ao iniciar** em **Configurações**). Lançadores em sandbox bloqueiam envio de teclas, ações de rato, ações de janela, ativar-se-já-estiver-aberto e volume (você recebe um aviso claro; o simples «executar programa» continua funcionando). Remapear teclas e expandir texto ficam fora do escopo — isso é trabalho do AutoHotkey.

## Como começar

1. Escolha o pacote adequado entre os arquivos da versão em [Releases](https://github.com/rockbenben/Clockwork/releases).
   - **`Clockwork-<versão>-setup.exe`** — Instala o Clockwork para o usuário atual em x64 e inclui o runtime do .NET.
   - **`Clockwork-<versão>-win-{x64,arm64}.zip`** — Inclui o runtime. Baixe e descompacte o ZIP da sua arquitetura.
   - **`Clockwork-<versão>-win-{x64,arm64}-needs-dotnet10.zip`** — ZIP compacto. Instale primeiro o [runtime de desktop do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) da arquitetura correspondente.
2. Faça duplo clique para abrir as configurações. Os exemplos de lembretes e o interruptor principal dos gestos do rato começam desativados. Crie ações na biblioteca ou a partir de modelos e configure as respetivas entradas.
3. Para executá-lo a cada inicialização: na aba **Configurações**, marque **Iniciar com o sistema** (registra uma tarefa agendada com direitos de administrador, evitando uma enxurrada de avisos do UAC na inicialização).

Depois ele fica na bandeja: duplo clique no ícone para abrir a janela, e o botão de fechar apenas a oculta de novo. Para sair de verdade, use **Sair** no menu de contexto da bandeja.

> [!IMPORTANT]
> **O exe não é assinado**, então o SmartScreen mostra «O Windows protegeu o seu PC» no primeiro uso — clique em **Mais informações → Executar assim mesmo**. Algum antivírus também pode alertar: gravar chaves Run do registro e tarefas agendadas é exatamente o que um gerenciador de inicialização faz — e também o que o malware faz; de fora não dá para distinguir. Se preferir não aceitar por confiança, [compile você mesmo](../../CONTRIBUTING.md) — mesmo resultado, binário seu. Cada release inclui também um `SHA256SUMS.txt` e uma atestação de build do GitHub: `gh attestation verify <arquivo> -R rockbenben/Clockwork` comprova que o download foi compilado pela CI deste repositório, não no notebook de alguém.

**Guia completo** — cada campo, cada caso limite: [English](../USAGE.md) · [中文](../USAGE.zh.md)

## Dicas

- **Edite ações guardadas** na página de ações. Os lembretes usam uma definição partilhada ou conteúdo privado.
- **Arraste as linhas para reordenar.** Use os controlos do editor composto para mover passos e blocos.
- **Teste o rascunho antes de guardar.** Guarde a biblioteca para publicar a definição nas entradas partilhadas.
- **Duplicar cria conteúdo independente.** As referências do painel, atalhos, arranque e gestos removem-se separadamente; as dependências são mostradas antes de eliminar uma definição.
- Dar um duplo clique em `Clockwork.exe` só abre a janela; **não** reexecuta a lista de inicialização. Para isso use **Reexecutar lista de inicialização** na bandeja. — pergunta primeiro e mostra o que esta execução repetiria.

## Sobre o Plano 365 Open Source

Projeto **#020** do [Plano 365 Open Source](https://github.com/rockbenben/365opensource) — uma pessoa + IA, mais de 300 projetos open-source em um ano.

[Envie sua ideia →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
