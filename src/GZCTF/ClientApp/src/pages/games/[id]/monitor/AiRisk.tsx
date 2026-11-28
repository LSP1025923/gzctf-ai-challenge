import {
  ActionIcon,
  Alert,
  Avatar,
  Badge,
  Button,
  Group,
  Modal,
  Paper,
  ScrollArea,
  Select,
  Stack,
  Table,
  Text,
  Textarea,
  Tooltip,
} from '@mantine/core'
import { showNotification } from '@mantine/notifications'
import {
  mdiAlertOutline,
  mdiArrowLeftBold,
  mdiArrowRightBold,
  mdiCheck,
  mdiChevronRight,
  mdiClose,
  mdiInformationOutline,
  mdiPencilOutline,
  mdiReplay,
  mdiShieldCheckOutline,
} from '@mdi/js'
import { Icon } from '@mdi/react'
import * as signalR from '@microsoft/signalr'
import dayjs from 'dayjs'
import { FC, useEffect, useMemo, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useParams } from 'react-router'
import { Empty } from '@Components/Empty'
import { WithGameMonitor } from '@Components/WithGameMonitor'
import { handleAxiosError } from '@Utils/ApiHelper'
import { useLanguage } from '@Utils/I18n'
import { useGame } from '@Hooks/useGame'
import api, { ContentType } from '@Api'
import tableClasses from '@Styles/Table.module.css'

const ITEM_COUNT_PER_PAGE = 30
const EVENT_FETCH_PAGE = 100

type AiRiskLevel = 'Low' | 'Medium' | 'High'
type AiRiskStatus = 'Pending' | 'Confirmed' | 'Dismissed' | 'Inconclusive'
type AiRiskFilter = AiRiskStatus | 'All'
type AiRiskEvidenceType =
  | 'NetworkDomain'
  | 'AgentHeader'
  | 'Honeypot'
  | 'CanaryFlag'
  | 'TlsFingerprint'
  | 'ClientFingerprint'
  | 'SshFingerprint'
  | 'ReconProbe'
  | 'ProbeFetch'
  | 'ScriptedClient'

interface AiRiskTeamModel {
  id: number
  name: string
  avatar?: string
}

interface AiRiskClientProfileModel {
  participationId: number
  team: AiRiskTeamModel
  evidenceCounts: Record<string, number>
  indicators: string[]
  totalScore: number
  pendingCount: number
  strongCount: number
  lastObservedUtc?: number
}

interface AiRiskEventModel {
  id: number
  observedAtUtc: number
  team: AiRiskTeamModel
  userName?: string
  evidenceType: AiRiskEvidenceType
  indicator: string
  protocol?: string
  destinationPort?: number
  bytesSent?: number
  bytesReceived?: number
  attributionAmbiguous: boolean
  score: number
  level: AiRiskLevel
  status: AiRiskStatus
  reasons: string[]
  challenge?: {
    id: number
    title: string
  }
  submissionId?: number
  reviewedAtUtc?: number
  reviewerName?: string
  reviewNote?: string
  version: number
}

interface AiRiskEventResponse {
  data: AiRiskEventModel[]
  length: number
  total: number
}

interface ReviewModel {
  status: Exclude<AiRiskStatus, 'Pending'>
  note: string
  version: number
}

interface SelectedTeam extends AiRiskTeamModel {
  participationId: number
}

const riskColors: Record<AiRiskLevel, string> = {
  Low: 'yellow',
  Medium: 'orange',
  High: 'red',
}

const statusColors: Record<AiRiskStatus, string> = {
  Pending: 'blue',
  Confirmed: 'red',
  Dismissed: 'gray',
  Inconclusive: 'yellow',
}

const evidenceColors: Record<AiRiskEvidenceType, string> = {
  NetworkDomain: 'blue',
  AgentHeader: 'red',
  Honeypot: 'orange',
  CanaryFlag: 'gray',
  TlsFingerprint: 'grape',
  ClientFingerprint: 'violet',
  SshFingerprint: 'indigo',
  ReconProbe: 'cyan',
  ProbeFetch: 'lime',
  ScriptedClient: 'teal',
}

const scoreColor = (score: number) => (score >= 70 ? 'red' : score >= 40 ? 'orange' : 'yellow')

const formatBytes = (value: number) => {
  if (!Number.isFinite(value) || value <= 0) return '0 B'

  const units = ['B', 'KiB', 'MiB', 'GiB']
  const index = Math.min(Math.floor(Math.log(value) / Math.log(1024)), units.length - 1)
  const amount = value / 1024 ** index
  return `${amount.toFixed(index === 0 ? 0 : 1)} ${units[index]}`
}

interface AiRiskGameProps {
  gameId: number
}

const AiRiskGame: FC<AiRiskGameProps> = ({ gameId }) => {
  const { game } = useGame(gameId)
  const { locale } = useLanguage()
  const { t } = useTranslation()

  const [selectedTeam, setSelectedTeam] = useState<SelectedTeam>()
  const [profiles, setProfiles] = useState<AiRiskClientProfileModel[]>()
  const [teamEvents, setTeamEvents] = useState<AiRiskEventModel[]>()
  const [activePage, setActivePage] = useState(1)
  const [status, setStatus] = useState<AiRiskFilter>('All')
  const [refreshVersion, setRefreshVersion] = useState(0)
  const [reviewTarget, setReviewTarget] = useState<AiRiskEventModel>()
  const [reviewStatus, setReviewStatus] = useState<Exclude<AiRiskStatus, 'Pending'>>('Inconclusive')
  const [reviewNote, setReviewNote] = useState('')
  const [reviewing, setReviewing] = useState(false)

  const viewport = useRef<HTMLDivElement>(null)
  const requestSequence = useRef(0)
  useEffect(() => {
    viewport.current?.scrollTo({ top: 0, behavior: 'smooth' })
  }, [activePage])

  useEffect(() => {
    if (selectedTeam) return

    const controller = new AbortController()
    const requestId = ++requestSequence.current

    const fetchProfiles = async () => {
      try {
        const response = await api.request<AiRiskClientProfileModel[]>({
          path: `/api/games/${gameId}/ai-risk/profiles`,
          method: 'GET',
          format: 'json',
          signal: controller.signal,
        })

        if (requestId !== requestSequence.current) return

        setProfiles(response.data)
      } catch (err) {
        if (controller.signal.aborted || requestId !== requestSequence.current) return

        const message = await handleAxiosError(err)
        if (controller.signal.aborted || requestId !== requestSequence.current) return

        showNotification({
          color: 'red',
          title: t('game.ai_risk.notification.fetch_failed'),
          message,
          icon: <Icon path={mdiClose} size={1} />,
        })

        setProfiles([])
      }
    }

    fetchProfiles()

    return () => controller.abort()
  }, [gameId, refreshVersion, selectedTeam, t])

  useEffect(() => {
    if (!selectedTeam) return

    const controller = new AbortController()
    const requestId = ++requestSequence.current

    const fetchTeamEvents = async () => {
      try {
        const collected: AiRiskEventModel[] = []
        let skip = 0
        let total = Number.POSITIVE_INFINITY
        while (collected.length < total) {
          const response = await api.request<AiRiskEventResponse>({
            path: `/api/games/${gameId}/ai-risk/events`,
            method: 'GET',
            query: { count: EVENT_FETCH_PAGE, skip },
            format: 'json',
            signal: controller.signal,
          })

          if (requestId !== requestSequence.current) return

          const page = response.data.data
          collected.push(...page)
          total = response.data.total
          if (page.length === 0) break
          skip += EVENT_FETCH_PAGE
        }

        setTeamEvents(collected.filter((event) => event.team.id === selectedTeam.id))
      } catch (err) {
        if (controller.signal.aborted || requestId !== requestSequence.current) return

        const message = await handleAxiosError(err)
        if (controller.signal.aborted || requestId !== requestSequence.current) return

        showNotification({
          color: 'red',
          title: t('game.ai_risk.notification.fetch_failed'),
          message,
          icon: <Icon path={mdiClose} size={1} />,
        })

        setTeamEvents([])
      }
    }

    fetchTeamEvents()

    return () => controller.abort()
  }, [gameId, refreshVersion, selectedTeam, t])

  const filteredEvents = useMemo(() => {
    if (!teamEvents) return undefined
    return status === 'All' ? teamEvents : teamEvents.filter((event) => event.status === status)
  }, [teamEvents, status])

  const total = filteredEvents?.length ?? 0
  const lastPage = Math.max(1, Math.ceil(total / ITEM_COUNT_PER_PAGE))
  const pageEvents = filteredEvents?.slice((activePage - 1) * ITEM_COUNT_PER_PAGE, activePage * ITEM_COUNT_PER_PAGE)

  useEffect(() => {
    if (activePage > lastPage) setActivePage(lastPage)
  }, [activePage, lastPage])

  useEffect(() => {
    if (!game) return

    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`/hub/monitor?game=${gameId}`)
      .withHubProtocol(new signalR.JsonHubProtocol())
      .withAutomaticReconnect()
      .configureLogging(signalR.LogLevel.None)
      .build()

    connection.serverTimeoutInMilliseconds = 60 * 1000 * 60 * 2

    let refreshTimer: number | undefined
    const scheduleRefresh = () => {
      if (refreshTimer !== undefined) return

      refreshTimer = window.setTimeout(() => {
        refreshTimer = undefined
        setRefreshVersion((value) => value + 1)
      }, 300)
    }

    connection.on('ReceivedAiRiskEvent', scheduleRefresh)

    connection.start().catch((err) => console.error(err))

    return () => {
      if (refreshTimer !== undefined) window.clearTimeout(refreshTimer)
      connection.stop().catch((err) => console.error(err))
    }
  }, [game, gameId])

  const openTeam = (profile: AiRiskClientProfileModel) => {
    setSelectedTeam({
      participationId: profile.participationId,
      id: profile.team.id,
      name: profile.team.name,
      avatar: profile.team.avatar,
    })
    setTeamEvents(undefined)
    setActivePage(1)
    setStatus('All')
  }

  const closeTeam = () => {
    setSelectedTeam(undefined)
    setTeamEvents(undefined)
    setActivePage(1)
    setStatus('All')
  }

  const openReview = (event: AiRiskEventModel) => {
    setReviewTarget(event)
    setReviewStatus(event.status === 'Pending' ? 'Inconclusive' : event.status)
    setReviewNote(event.reviewNote ?? '')
  }

  const submitReview = async () => {
    if (!reviewTarget || reviewNote.trim().length < 3) return

    setReviewing(true)
    try {
      const body: ReviewModel = {
        status: reviewStatus,
        note: reviewNote.trim(),
        version: reviewTarget.version,
      }
      await api.request<AiRiskEventModel>({
        path: `/api/games/${gameId}/ai-risk/events/${reviewTarget.id}/review`,
        method: 'PUT',
        body,
        type: ContentType.Json,
        format: 'json',
      })

      setReviewTarget(undefined)
      setRefreshVersion((value) => value + 1)
      showNotification({
        color: 'teal',
        message: t('game.ai_risk.notification.review_saved'),
        icon: <Icon path={mdiCheck} size={1} />,
      })
    } catch (err) {
      showNotification({
        color: 'red',
        title: t('game.ai_risk.notification.review_failed'),
        message: await handleAxiosError(err),
        icon: <Icon path={mdiClose} size={1} />,
      })
    } finally {
      setReviewing(false)
    }
  }

  const formatReason = (reason: string) => {
    const [code, detail] = reason.split(':', 2)
    const key = `game.ai_risk.reason.${code}`
    const translated = t(key, { detail })
    return translated === key ? reason : translated
  }

  const evidenceBadge = (evidenceType: string, count?: number) => (
    <Badge
      key={evidenceType}
      color={evidenceColors[evidenceType as AiRiskEvidenceType] ?? 'gray'}
      variant="light"
      size="xs"
    >
      {t(`game.ai_risk.evidence_type.${evidenceType}`)}
      {count !== undefined && ` × ${count}`}
    </Badge>
  )

  const evidenceSummary = (event: AiRiskEventModel) => (
    <Stack gap={2}>
      <Group gap="xs" wrap="nowrap">
        {evidenceBadge(event.evidenceType)}
        <Text size="sm" fw={600} ff="monospace">
          {event.indicator}
        </Text>
      </Group>
      {event.evidenceType === 'NetworkDomain' && (
        <Text size="xs" c="dimmed" ff="monospace">
          {event.protocol?.toUpperCase() ?? '-'}:{event.destinationPort ?? '-'} · {formatBytes(event.bytesSent ?? 0)} /{' '}
          {formatBytes(event.bytesReceived ?? 0)}
        </Text>
      )}
    </Stack>
  )

  const teamRows = profiles?.map((profile) => (
    <Table.Tr key={profile.participationId} className={tableClasses.clickable} onClick={() => openTeam(profile)}>
      <Table.Td>
        <Group gap="xs" wrap="nowrap">
          <Avatar src={profile.team.avatar} size="sm" name={profile.team.name} color="initials" />
          <Text size="sm" fw={600} textWrap="nowrap">
            {profile.team.name}
          </Text>
        </Group>
      </Table.Td>
      <Table.Td>
        <Group gap={6} wrap="nowrap">
          {profile.strongCount > 0 && (
            <Badge color="red" variant="filled" size="xs">
              {t('game.ai_risk.profile.strong')} × {profile.strongCount}
            </Badge>
          )}
          {profile.pendingCount > 0 && (
            <Badge color="yellow" variant="outline" size="xs">
              {t('game.ai_risk.status.Pending')} × {profile.pendingCount}
            </Badge>
          )}
          {profile.strongCount === 0 && profile.pendingCount === 0 && (
            <Text size="xs" c="dimmed" textWrap="nowrap">
              -
            </Text>
          )}
        </Group>
      </Table.Td>
      <Table.Td>
        <Group gap={6} wrap="nowrap">
          {Object.entries(profile.evidenceCounts).map(([evidenceType, count]) =>
            count > 0 ? evidenceBadge(evidenceType, count) : null
          )}
        </Group>
      </Table.Td>
      <Table.Td>
        <Badge color={scoreColor(profile.totalScore)} variant="light">
          {profile.totalScore}
        </Badge>
      </Table.Td>
      <Table.Td>
        <Stack gap={0}>
          {profile.indicators.slice(0, 4).map((indicator) => (
            <Text key={indicator} size="xs" ff="monospace" textWrap="nowrap">
              {indicator}
            </Text>
          ))}
          {profile.indicators.length > 4 && (
            <Text size="xs" c="dimmed">
              +{profile.indicators.length - 4}
            </Text>
          )}
          {profile.indicators.length === 0 && (
            <Text size="xs" c="dimmed" textWrap="nowrap">
              -
            </Text>
          )}
        </Stack>
      </Table.Td>
      <Table.Td ff="monospace">
        <Text size="sm" fw={500} textWrap="nowrap">
          {profile.lastObservedUtc ? dayjs(profile.lastObservedUtc).locale(locale).format('SL HH:mm:ss') : '-'}
        </Text>
      </Table.Td>
      <Table.Td w="3rem">
        <Text c="dimmed">
          <Icon path={mdiChevronRight} size={1} />
        </Text>
      </Table.Td>
    </Table.Tr>
  ))

  const rows = pageEvents?.map((event) => (
    <Table.Tr key={event.id}>
      <Table.Td ff="monospace">
        <Text size="sm" fw={500} textWrap="nowrap">
          {dayjs(event.observedAtUtc).locale(locale).format('SL HH:mm:ss')}
        </Text>
      </Table.Td>
      <Table.Td>{evidenceSummary(event)}</Table.Td>
      <Table.Td>
        <Group gap="xs" wrap="nowrap">
          <Badge color={riskColors[event.level]} variant="light">
            {event.score}
          </Badge>
          <Text size="xs" fw={600} c={riskColors[event.level]}>
            {t(`game.ai_risk.level.${event.level}`)}
          </Text>
        </Group>
      </Table.Td>
      <Table.Td>
        <Stack gap={4}>
          {event.reasons.map((reason) => (
            <Text key={reason} size="xs">
              {formatReason(reason)}
            </Text>
          ))}
          {event.attributionAmbiguous && (
            <Badge color="yellow" variant="outline" size="xs">
              {t('game.ai_risk.ambiguous')}
            </Badge>
          )}
          {event.userName && (
            <Text size="xs" c="dimmed" textWrap="nowrap">
              {event.userName}
            </Text>
          )}
          {event.challenge && (
            <Text size="xs" c="dimmed">
              {event.challenge.title}
              {event.submissionId ? ` #${event.submissionId}` : ''}
            </Text>
          )}
        </Stack>
      </Table.Td>
      <Table.Td>
        <Stack gap={2}>
          <Badge color={statusColors[event.status]} variant="light">
            {t(`game.ai_risk.status.${event.status}`)}
          </Badge>
          {event.reviewerName && (
            <Text size="xs" c="dimmed">
              {event.reviewerName}
            </Text>
          )}
        </Stack>
      </Table.Td>
      <Table.Td>
        <Tooltip label={t('game.ai_risk.action.review')}>
          <ActionIcon variant="subtle" onClick={() => openReview(event)}>
            <Icon path={mdiPencilOutline} size={0.9} />
          </ActionIcon>
        </Tooltip>
      </Table.Td>
    </Table.Tr>
  ))

  return (
    <WithGameMonitor isLoading={selectedTeam ? !teamEvents : !profiles}>
      <Alert color="yellow" icon={<Icon path={mdiInformationOutline} size={1} />}>
        {t('game.ai_risk.disclaimer')}
      </Alert>

      {selectedTeam ? (
        <Group justify="space-between" w="100%">
          <Group gap="xs">
            <Tooltip label={t('game.ai_risk.action.back')}>
              <ActionIcon size="lg" variant="light" onClick={closeTeam}>
                <Icon path={mdiArrowLeftBold} size={1} />
              </ActionIcon>
            </Tooltip>
            <Avatar src={selectedTeam.avatar} size="sm" name={selectedTeam.name} color="initials" />
            <Text fw={600} size="lg" textWrap="nowrap">
              {selectedTeam.name}
            </Text>
            <Badge variant="light" size="lg">
              {t('game.ai_risk.total', { count: total })}
            </Badge>
          </Group>

          <Group gap="xs">
            <Select
              w="11rem"
              value={status}
              allowDeselect={false}
              onChange={(value) => {
                setStatus((value ?? 'All') as AiRiskFilter)
                setActivePage(1)
              }}
              data={[
                { value: 'All', label: t('game.ai_risk.status.All') },
                { value: 'Pending', label: t('game.ai_risk.status.Pending') },
                { value: 'Confirmed', label: t('game.ai_risk.status.Confirmed') },
                { value: 'Dismissed', label: t('game.ai_risk.status.Dismissed') },
                { value: 'Inconclusive', label: t('game.ai_risk.status.Inconclusive') },
              ]}
            />
            <Tooltip label={t('game.ai_risk.action.refresh')}>
              <ActionIcon size="lg" onClick={() => setRefreshVersion((value) => value + 1)}>
                <Icon path={mdiReplay} size={1} />
              </ActionIcon>
            </Tooltip>
            <ActionIcon size="lg" disabled={activePage <= 1} onClick={() => setActivePage(activePage - 1)}>
              <Icon path={mdiArrowLeftBold} size={1} />
            </ActionIcon>
            <ActionIcon
              size="lg"
              disabled={activePage * ITEM_COUNT_PER_PAGE >= total}
              onClick={() => setActivePage(activePage + 1)}
            >
              <Icon path={mdiArrowRightBold} size={1} />
            </ActionIcon>
          </Group>
        </Group>
      ) : (
        <Group justify="space-between" w="100%">
          <Group gap="sm">
            <Badge variant="light" size="lg">
              {t('game.ai_risk.teams_total', { count: profiles?.length ?? 0 })}
            </Badge>
          </Group>

          <Tooltip label={t('game.ai_risk.action.refresh')}>
            <ActionIcon size="lg" onClick={() => setRefreshVersion((value) => value + 1)}>
              <Icon path={mdiReplay} size={1} />
            </ActionIcon>
          </Tooltip>
        </Group>
      )}

      <Paper shadow="md" p="md">
        {selectedTeam ? (
          pageEvents?.length === 0 ? (
            <Empty
              mdiPath={status === 'All' || status === 'Pending' ? mdiShieldCheckOutline : mdiAlertOutline}
              description={t('game.ai_risk.empty')}
            />
          ) : (
            <ScrollArea viewportRef={viewport} offsetScrollbars h="calc(100vh - 260px)">
              <Table className={tableClasses.table} miw={860} verticalSpacing="sm">
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>{t('common.label.time')}</Table.Th>
                    <Table.Th>{t('game.ai_risk.label.destination')}</Table.Th>
                    <Table.Th>{t('game.ai_risk.label.risk')}</Table.Th>
                    <Table.Th>{t('game.ai_risk.label.evidence')}</Table.Th>
                    <Table.Th>{t('game.ai_risk.label.status')}</Table.Th>
                    <Table.Th w="3rem" />
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>{rows}</Table.Tbody>
              </Table>
            </ScrollArea>
          )
        ) : profiles?.length === 0 ? (
          <Empty mdiPath={mdiShieldCheckOutline} description={t('game.ai_risk.empty_teams')} />
        ) : (
          <ScrollArea viewportRef={viewport} offsetScrollbars h="calc(100vh - 260px)">
            <Table className={tableClasses.table} miw={980} verticalSpacing="sm">
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>{t('common.label.team')}</Table.Th>
                  <Table.Th>{t('game.ai_risk.label.pending')}</Table.Th>
                  <Table.Th>{t('game.ai_risk.profile.label.signals')}</Table.Th>
                  <Table.Th>{t('game.ai_risk.profile.label.score')}</Table.Th>
                  <Table.Th>{t('game.ai_risk.profile.label.indicators')}</Table.Th>
                  <Table.Th>{t('game.ai_risk.profile.label.last_seen')}</Table.Th>
                  <Table.Th w="3rem" />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>{teamRows}</Table.Tbody>
            </Table>
          </ScrollArea>
        )}
      </Paper>

      <Modal
        opened={reviewTarget !== undefined}
        onClose={() => setReviewTarget(undefined)}
        title={t('game.ai_risk.review.title')}
        centered
      >
        <Stack>
          {reviewTarget && (
            <Stack gap={4}>
              <Text fw={600}>{reviewTarget.team.name}</Text>
              {evidenceSummary(reviewTarget)}
            </Stack>
          )}
          <Select
            label={t('game.ai_risk.label.status')}
            value={reviewStatus}
            allowDeselect={false}
            onChange={(value) => value && setReviewStatus(value as Exclude<AiRiskStatus, 'Pending'>)}
            data={[
              { value: 'Confirmed', label: t('game.ai_risk.status.Confirmed') },
              { value: 'Dismissed', label: t('game.ai_risk.status.Dismissed') },
              { value: 'Inconclusive', label: t('game.ai_risk.status.Inconclusive') },
            ]}
          />
          <Textarea
            label={t('game.ai_risk.review.note')}
            description={t('game.ai_risk.review.note_description')}
            minRows={4}
            maxLength={500}
            value={reviewNote}
            onChange={(event) => setReviewNote(event.currentTarget.value)}
          />
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setReviewTarget(undefined)}>
              {t('common.modal.cancel')}
            </Button>
            <Button
              loading={reviewing}
              disabled={reviewNote.trim().length < 3}
              leftSection={<Icon path={mdiCheck} size={0.9} />}
              onClick={submitReview}
            >
              {t('game.ai_risk.action.save_review')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </WithGameMonitor>
  )
}

const AiRisk: FC = () => {
  const { id } = useParams()
  const gameId = parseInt(id ?? '-1')

  return <AiRiskGame key={gameId} gameId={gameId} />
}

export default AiRisk
