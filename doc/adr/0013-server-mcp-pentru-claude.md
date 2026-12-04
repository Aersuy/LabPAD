# ADR 0013 - Server MCP: Claude observa si opereaza sistemul

Stare: Acceptat (2026-12-04).

## Context

Cerinta: un server MCP conectat la Claude ca *custom connector*, integrat astfel incat AI-ul sa fie
util. Un sistem distribuit e greu de inteles din exterior: starea e impartita intre proxy (breaker,
cache, latente), noduri, baza si loguri pe doua VM-uri. Exact aici un asistent care poate interoga
toate aceste surse si le poate pune cap la cap aduce valoare.

## Optiuni considerate

| Optiune | Pentru | Contra |
| --- | --- | --- |
| A. AI in pipeline (rezumat al testelor picate) | simplu | folosit rar; nu ajuta la sistemul care ruleaza |
| B. Chatbot in aplicatie (API Anthropic) | vizibil | cheie API, cost per apel; dubleaza ce face deja Claude |
| **C. Server MCP cu unelte de observare si operare** | Claude raspunde la "de ce nu ajung mesajele la bob?" combinand metrici, livrari si loguri; zero cost de inferenta pe server | endpoint public, deci trebuie protejat |

## Decizie

Optiunea C: `src/integration-service/WarehouseMcp`, SDK-ul oficial `ModelContextProtocol.AspNetCore`,
transport Streamable HTTP, **stateless** (un deploy sau o repornire nu rupe nicio sesiune).

| Unealta | Ce face | Tip |
| --- | --- | --- |
| `get_system_health` | verdict (healthy/degraded/down) + constatari concrete: breaker deschis, rata de esec, p95, erori Memorystore, fault injection activ | citire |
| `get_proxy_metrics` | metricile brute ale proxy-ului | citire |
| `get_recent_logs` | ultimele linii ale unui serviciu din Cloud Logging | citire |
| `get_deployment_info` | ce commit ruleaza, unde | citire |
| `list_messages`, `get_message`, `get_message_deliveries` | mesajele si starea livrarilor per receiver | citire |
| `find_undelivered_messages` | mesajele neconfirmate de toti receiverii (pending / dead-lettered) cu ultima eroare | citire |
| `publish_message` | publica un mesaj, ca un sender | scriere |
| `list_nodes`, `set_node_fault`, `set_proxy_cache` | experimente de rezilienta: un nod lent/cazut, cache oprit | operare (`MCP_OPERATIONS_ENABLED`) |

Regulile de diagnostic sunt functii pure (`SystemDiagnosis`), testate separat; `ServerInstructions`
ii spune lui Claude cum e construit sistemul si in ce ordine sa foloseasca uneltele.

**Securitate.** Un custom connector se configureaza doar cu un URL, deci secretul sta in cale:
`/mcp/<token>` (capability URL, peste HTTPS). Tokenul (40 caractere) e generat de Terraform, tinut in
Secret Manager; o cale gresita primeste 404, ca o cale inexistenta, comparatia e in timp constant. nginx
blocheaza `/admin` si `/proxy/admin` din internet: doar serverul MCP (din retea interna) le atinge.
Serverul nu porneste fara token decat cu `MCP_ALLOW_ANONYMOUS=true` (doar local).

## Consecinte

- HTTPS vine de la Cloud Run (certificat Google), fara domeniu propriu.
- Logurile ajung in Cloud Logging prin driverul `gcplogs`; serverul MCP le citeste prin API-ul REST,
  cu tokenul service account-ului VM-ului (serverul de metadata), fara SDK si fara chei.
- Alternativa mai sigura pentru un mediu real: OAuth (MCP authorization) in locul tokenului in URL.
