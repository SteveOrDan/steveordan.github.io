using System;
using System.Collections.Generic;
using System.Linq;
using EditSystem.FurnitureEditMode;
using Input;
using SaveAndLoad;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Tilemaps;

namespace EditSystem.CellEditMode
{
    public enum PlayerNumTag
    {
        P1,
        P2,
        P3,
        P4
    }

    /// <summary>
    ///     <para><b>Preview</b>: Pending cells to be added on confirmation</para>
    ///     <para><b>Deletion</b>: Pending cells to be deleted on confirmation</para>
    ///     <para><b>Available</b>: Cells from where a player can start building (cells adjacent to the borders)</para>
    ///     <para><b>Paint frontier</b>: Cells that can be built, based on pending additions (empty with no additions)</para>
    /// </summary>
    public class CellEditModeManager : NetworkBehaviour, IEditModeManager
    {
        [HideInInspector] public UnityEvent onHiveChanged = new();

        /// The player ID I am building for. Set when starting the painting based on _playerIdToAvailableCells
        [HideInInspector] public ulong currentTargetId;

        // --- References ----------------------------------------------------------------------------------------------

        [Header("References")] [SerializeField]
        private Grid grid;

        [SerializeField] private RuleTile hexRuleTile;

        /// Map of player ID to building state with pending additions and deletions
        private readonly Dictionary<ulong, BuilderState> _builderStates = new();

        /// Cell's position -> Player ID owning the cell
        private readonly Dictionary<Vector3Int, ulong> _cellToPlayerId = new();

        /// Cell's position -> Tilemap (room) containing the cell
        private readonly Dictionary<Vector3Int, Tilemap> _cellToTilemap = new();

        /// Non deletable cells
        private readonly HashSet<Vector3Int> _lockedCells = new();

        /// The whole hive (visible)
        private readonly HashSet<Vector3Int> _occupiedCells = new();

        /// The available cells when player has pending additions (Updated on new cell painted)
        private readonly HashSet<Vector3Int> _paintFrontier = new();

        /// Map from player ID to list of starting points for construction.
        /// Updated only when committing changes, not when adding / removing pending cells
        private readonly Dictionary<ulong, HashSet<Vector3Int>> _playerIdToAvailableCells = new();

        public static CellEditModeManager Instance { get; private set; }

        private bool IsInitialized { get; set; }

        // Can change if:
        //  - Service is initialized 
        //  - Player is not alone in the game (Herobrine not included)
        //  - The player has no pending changes (additions nor deletions)
        public bool CanChangeTarget =>
            IsInitialized && HiveRegistry.GetAllPlayerIds().Count > 1 &&
            _builderStates.TryGetValue(NetworkManager.Singleton.LocalClientId, out var builderState) &&
            builderState.PendingAdditions.Count == 0 && builderState.PendingDeletions.Count == 0;

        // --- Hive state ----------------------------------------------------------------------------------------------

        private bool InEditMode => EditingSystemInputHandler.Instance.InEditMode;
        public IReadOnlyCollection<Vector3Int> OccupiedCells => _occupiedCells;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void Start()
        {
            HiveLoader.Instance.onHivesLoaded.AddListener(OnHivesLoaded);
        }

        private void OnDisable()
        {
            HiveLoader.Instance.onHivesLoaded.RemoveListener(OnHivesLoaded);
        }

        public void ResetHiveState()
        {
            _builderStates.Clear();
            _cellToPlayerId.Clear();
            _cellToTilemap.Clear();
            _lockedCells.Clear();
            _occupiedCells.Clear();
            _paintFrontier.Clear();
            _playerIdToAvailableCells.Clear();
            IsInitialized = false;
        }

        public void RemovePlayerCells(ulong playerId)
        {
            var removedCells = new List<Vector3Int>();
            foreach (var (cell, ownerId) in _cellToPlayerId)
                if (ownerId == playerId)
                    removedCells.Add(cell);

            foreach (var cell in removedCells)
            {
                _cellToPlayerId.Remove(cell);
                _cellToTilemap.Remove(cell);
                _occupiedCells.Remove(cell);
                _lockedCells.Remove(cell);
            }

            _builderStates.Remove(playerId);
            _playerIdToAvailableCells.Remove(playerId);

            foreach (var (builderId, state) in _builderStates)
            {
                state.PendingDeletions.ExceptWith(removedCells);

                if (state.TargetPlayerId != playerId) continue;

                state.TargetPlayerId = builderId;
                state.PendingAdditions.Clear();
            }

            var localId = NetworkManager.Singleton.LocalClientId;
            if (currentTargetId == playerId) currentTargetId = localId;

            ComputeAllPlayersAvailableCells();

            if (InEditMode && EditingSystemInputHandler.Instance.InCellEditMode &&
                _builderStates.ContainsKey(localId))
                RepaintLocalCellOverlays();

            onHiveChanged?.Invoke();
        }

        public Tilemap GetCellTilemap(Vector3Int cell)
        {
            return _cellToTilemap.GetValueOrDefault(cell);
        }

        public ulong GetCellOwner(Vector3Int cell)
        {
            return _cellToPlayerId.GetValueOrDefault(cell);
        }

        #region Exit Edit Mode

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ExitEditModeServerRpc(RpcParams rpcParams = default)
        {
            if (!IsInitialized) return;

            var builderId = rpcParams.Receive.SenderClientId;

            // Simply cancel current changes and clear visual (buildMode has already been set to false at this point)
            CancelPlacementClientRpc(builderId);
        }

        #endregion

        private void ComputeAllPlayersAvailableCells()
        {
            foreach (var playerId in HiveRegistry.GetAllPlayerIds())
            {
                var availableForPlayer = new HashSet<Vector3Int>();
                foreach (var cell in _occupiedCells)
                {
                    if (_cellToPlayerId.TryGetValue(cell, out var cellOwner) &&
                        cellOwner != playerId) continue;

                    foreach (var n in HexGrid.GetNeighbours(cell))
                        if (!_occupiedCells.Contains(n))
                            availableForPlayer.Add(n);
                }

                _playerIdToAvailableCells[playerId] = availableForPlayer;
            }
        }

        private void ComputePaintFrontier()
        {
            var localId = NetworkManager.Singleton.LocalClientId;
            _paintFrontier.Clear();

            foreach (var cell in _builderStates[localId].PendingAdditions)
            foreach (var n in HexGrid.GetNeighbours(cell))
                if (!_occupiedCells.Contains(n) && !_builderStates[localId].PendingAdditions.Contains(n))
                    _paintFrontier.Add(n);
        }

        /// <summary>
        ///     Shows the paintable cells for the building target.
        ///     <list type="bullet">
        ///         <item>
        ///             <description>If the player has no pending addition, shows the available cells</description>
        ///         </item>
        ///         <item>
        ///             <description>Else, shows the paint frontier</description>
        ///         </item>
        ///     </list>
        ///     Excludes cells that are in any pending additions list
        /// </summary>
        public void ShowPaintableCells()
        {
            if (!HiveRegistry.TryGet(NetworkManager.Singleton.LocalClientId, out var entry)) return;
            entry.PlayerHive.availableTilemap.ClearAllTiles();

            var localId = NetworkManager.Singleton.LocalClientId;

            var allPendingAdditions = new HashSet<Vector3Int>();
            foreach (var state in _builderStates.Values) allPendingAdditions.UnionWith(state.PendingAdditions);

            var allPendingDeletions = new HashSet<Vector3Int>();
            foreach (var state in _builderStates.Values) allPendingDeletions.UnionWith(state.PendingDeletions);

            var availableTilemap = entry.PlayerHive.availableTilemap;

            // Show available cells
            if (_builderStates[localId].PendingAdditions.Count == 0)
            {
                if (!_playerIdToAvailableCells.TryGetValue(currentTargetId, out var availableCells)) return;

                // Show all player's available cells except the ones occupied by a pending addition
                foreach (var cell in availableCells)
                {
                    if (allPendingAdditions.Contains(cell)) continue;

                    // Avoid showing cells connected only to pending deletions
                    var canShow = false;
                    foreach (var n in HexGrid.GetNeighbours(cell))
                    {
                        if (!_occupiedCells.Contains(n)) continue;
                        if (allPendingDeletions.Contains(n)) continue;
                        if (!_cellToPlayerId.TryGetValue(n, out var owner)) continue;
                        if (owner != currentTargetId) continue;

                        canShow = true;
                        break;
                    }

                    if (!canShow) continue;

                    availableTilemap.SetTile(cell, hexRuleTile);
                }
            }
            else // Show paint frontier
            {
                foreach (var cell in _paintFrontier)
                {
                    if (allPendingAdditions.Contains(cell)) continue;

                    availableTilemap.SetTile(cell, hexRuleTile);
                }
            }
        }

        /// <summary>
        ///     Repaints the available / preview / deletion tilemaps for the local player
        ///     from the current _builderStates. Used when entering Cell mode so the player
        ///     sees the same in-progress work they had before switching away.
        /// </summary>
        private void RepaintLocalCellOverlays()
        {
            var localId = NetworkManager.Singleton.LocalClientId;
            if (!HiveRegistry.TryGet(localId, out var entry)) return;
            if (!_builderStates.TryGetValue(localId, out var state)) return;

            var hive = entry.PlayerHive;

            // 1. Repaint pending additions on the preview tilemap
            hive.previewTilemap.ClearAllTiles();
            foreach (var cell in state.PendingAdditions)
                hive.previewTilemap.SetTile(cell, hexRuleTile);

            // 2. Repaint pending deletions on the deletion tilemap
            hive.deletionTilemap.ClearAllTiles();
            foreach (var cell in state.PendingDeletions)
                hive.deletionTilemap.SetTile(cell, hexRuleTile);

            // 3. Recompute the paint frontier from the pending additions so the
            //    "where can I keep building from here" highlight is correct.
            _paintFrontier.Clear();
            foreach (var addition in state.PendingAdditions)
            foreach (var n in HexGrid.GetNeighbours(addition))
            {
                if (_occupiedCells.Contains(n)) continue;
                if (state.PendingAdditions.Contains(n)) continue;
                _paintFrontier.Add(n);
            }

            // 4. Recompute available cells (in case other players changed things while
            //    we were in another mode) and paint them.
            ComputeAllPlayersAvailableCells();
            ShowPaintableCells();
        }

        /// <summary>
        ///     Hides the cell-mode overlays without touching _builderStates. Pending changes
        ///     remain stored on the server and will be re-shown by RepaintLocalCellOverlays
        ///     next time Cell mode is activated.
        /// </summary>
        private void HideLocalCellOverlays()
        {
            var localId = NetworkManager.Singleton.LocalClientId;
            if (!HiveRegistry.TryGet(localId, out var entry)) return;

            var hive = entry.PlayerHive;
            hive.availableTilemap.ClearAllTiles();
            hive.previewTilemap.ClearAllTiles();
            hive.deletionTilemap.ClearAllTiles();
        }

        private class BuilderState
        {
            public HashSet<Vector3Int> PendingAdditions = new();
            public HashSet<Vector3Int> PendingDeletions = new();
            public ulong TargetPlayerId;
        }

        #region Update Target ID

        public void UpdateTargetId(ulong newTargetId)
        {
            UpdateTargetIdServerRpc(newTargetId);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void UpdateTargetIdServerRpc(ulong newTargetId, RpcParams rpcParams = default)
        {
            var builderId = rpcParams.Receive.SenderClientId;

            if (_builderStates.TryGetValue(builderId, out var builderState))
                builderState.TargetPlayerId = newTargetId;
            else
                _builderStates[builderId] = new BuilderState
                {
                    TargetPlayerId = newTargetId
                };

            UpdateTargetIdClientRpc(newTargetId, builderId);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void UpdateTargetIdClientRpc(ulong newTargetId, ulong builderId)
        {
            if (NetworkManager.IsHost)
                return;

            if (_builderStates.TryGetValue(builderId, out var builderState))
                builderState.TargetPlayerId = newTargetId;
            else
                _builderStates[builderId] = new BuilderState
                {
                    TargetPlayerId = newTargetId
                };
        }

        #endregion

        #region Initialization

        private void OnHivesLoaded(List<ulong> playersId)
        {
            foreach (var playerId in playersId) RegisterPlayerHive(playerId);

            ComputeAllPlayersAvailableCells();

            IsInitialized = true;
            onHiveChanged?.Invoke();
        }

        /// Set up building system's variables by accessing HiveRegistry
        private void RegisterPlayerHive(ulong playerId)
        {
            if (!HiveRegistry.TryGet(playerId, out var entry))
            {
                Debug.LogError($"[BuildingSystem] RegisterPlayerHive called for unregistered player {playerId}.");
                return;
            }

            var playerHive = entry.PlayerHive;

            foreach (var tm in playerHive.roomsParent.GetComponentsInChildren<Tilemap>())
            {
                tm.CompressBounds();

                foreach (var cell in tm.cellBounds.allPositionsWithin)
                {
                    if (!tm.HasTile(cell)) continue;

                    _occupiedCells.Add(cell);
                    _cellToPlayerId[cell] = playerId;
                    _cellToTilemap[cell] = tm;
                }
            }

            foreach (var room in entry.HiveData.rooms)
                if (room.isLocked || room.isPermaLocked)
                    foreach (var cell in room.cellPositions)
                        _lockedCells.Add(
                            (Vector3Int)HexGrid.AxialToOddQ(HexGrid.OddQToAxial(cell) + entry.AxialOffset));

            playerHive.SetPlayerNumTag(entry.PlayerNumTag);

            // Populate _builderStates
            if (!_builderStates.ContainsKey(playerId))
                _builderStates[playerId] = new BuilderState
                {
                    TargetPlayerId = playerId
                };
        }

        #endregion

        #region Enter Edit Mode

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void EnterEditModeServerRpc(RpcParams rpcParams = default)
        {
            if (!IsInitialized) return;

            var builderId = rpcParams.Receive.SenderClientId;

            // Ensure builder has a state and a default target (own player)
            if (!_builderStates.ContainsKey(builderId))
                _builderStates[builderId] = new BuilderState
                {
                    TargetPlayerId = builderId
                };

            // Serialize current pending snapshot so the entering builder is up to date
            var snapshot = SerializeBuildModeSnapshot();
            EnterEditModeClientRpc(builderId, snapshot);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void EnterEditModeClientRpc(ulong builderId, string snapshotJson)
        {
            var localId = NetworkManager.Singleton.LocalClientId;

            // Apply snapshot only for the local player entering build mode
            if (builderId == localId)
            {
                Debug.Log("Showing available cells");
                currentTargetId = localId;
                ApplyBuildModeSnapshot(snapshotJson);
            }

            // Notify all players to update their _builderStates dictionary (sender included)
            if (!_builderStates.ContainsKey(builderId))
                _builderStates[builderId] = new BuilderState
                {
                    TargetPlayerId = builderId
                };
        }

        private void ApplyBuildModeSnapshot(string snapshotJson)
        {
            // Deserialize snapshot
            var snapshot = DeserializeSnapshot(snapshotJson);
            if (snapshot == null) return;

            // Update _builderStates and set tilemaps for additions and deletions
            foreach (var builder in snapshot.builders)
            {
                var builderId = ulong.Parse(builder.builderId);
                var targetId = ulong.Parse(builder.targetId);

                if (!HiveRegistry.TryGet(builderId, out var builderEntry)) continue;

                var pendingCells = new HashSet<Vector3Int>();
                var pendingDeletions = new HashSet<Vector3Int>();

                foreach (var cellEntry in builder.additionCells)
                {
                    var newCell = new Vector3Int(cellEntry.x, cellEntry.y, cellEntry.z);

                    pendingCells.Add(newCell);
                    builderEntry.PlayerHive.previewTilemap.SetTile(newCell, hexRuleTile);
                }

                foreach (var cellEntry in builder.deletionCells)
                {
                    var newCell = new Vector3Int(cellEntry.x, cellEntry.y, cellEntry.z);

                    pendingDeletions.Add(newCell);
                    builderEntry.PlayerHive.deletionTilemap.SetTile(newCell, hexRuleTile);
                }

                _builderStates[builderId] = new BuilderState
                {
                    TargetPlayerId = targetId,
                    PendingAdditions = pendingCells,
                    PendingDeletions = pendingDeletions
                };
            }

            ComputeAllPlayersAvailableCells();
            ShowPaintableCells();
        }

        #endregion

        #region Cells Addition

        public void HandlePaintInput(Vector3Int hoveredCell)
        {
            var localId = NetworkManager.Singleton.LocalClientId;

            // LMB on a deletion mark -> unmark it
            if (_builderStates[localId].PendingDeletions.Contains(hoveredCell))
            {
                TryUnmarkDeletion(hoveredCell);
                return;
            }

            // LMB on an available cell -> paint
            var isAvailable = _builderStates[localId].PendingAdditions.Count == 0
                ? _playerIdToAvailableCells[currentTargetId].Contains(hoveredCell)
                : _paintFrontier.Contains(hoveredCell);
            if (isAvailable)
            {
                var allPendingDeletions = new HashSet<Vector3Int>();
                foreach (var state in _builderStates.Values) allPendingDeletions.UnionWith(state.PendingDeletions);

                var canPaint = false;
                foreach (var n in HexGrid.GetNeighbours(hoveredCell))
                    if (_builderStates[localId].PendingAdditions.Contains(n) ||
                        (_occupiedCells.Contains(n) &&
                         _cellToPlayerId[n] == currentTargetId &&
                         !allPendingDeletions.Contains(n)))
                    {
                        canPaint = true;
                        break;
                    }

                if (canPaint) TryPaintCell(hoveredCell);
            }
        }

        private void TryUnmarkDeletion(Vector3Int cell)
        {
            TryUnmarkDeletionServerRpc(cell);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void TryUnmarkDeletionServerRpc(Vector3Int cell, RpcParams rpcParams = default)
        {
            var builderId = rpcParams.Receive.SenderClientId;

            // Can only unmark self-made deletions
            if (!_builderStates[builderId].PendingDeletions.Contains(cell)) return;

            _builderStates[builderId].PendingDeletions.Remove(cell);

            UnmarkDeletionClientRpc(cell, builderId);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void UnmarkDeletionClientRpc(Vector3Int cell, ulong builderPlayerId)
        {
            _builderStates[builderPlayerId].PendingDeletions.Remove(cell);

            if (!InEditMode) return;

            HiveRegistry.TryGet(builderPlayerId, out var builderEntry);
            builderEntry.PlayerHive.deletionTilemap.SetTile(cell, null);

            ShowPaintableCells();
        }

        private void TryPaintCell(Vector3Int cell)
        {
            TryPaintCellServerRpc(cell);
        }

        // Sends the server the position of the cell the client is trying to build
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void TryPaintCellServerRpc(Vector3Int cell, RpcParams rpcParams = default)
        {
            // Check if cell can be painted and notify everyone (builder included)
            foreach (var builderState in _builderStates.Values)
                if (builderState.PendingAdditions.Contains(cell))
                    return;

            var builderId = rpcParams.Receive.SenderClientId;

            // Update data on server
            _builderStates[builderId].PendingAdditions.Add(cell);

            // The cell can be built -> notify
            PaintCellClientRpc(cell, builderId);
        }

        // Sends to the client who tried 
        [Rpc(SendTo.ClientsAndHost)]
        private void PaintCellClientRpc(Vector3Int cell, ulong builderPlayerId)
        {
            _builderStates[builderPlayerId].PendingAdditions.Add(cell);

            if (!InEditMode) return;

            var localId = NetworkManager.Singleton.LocalClientId;

            // Add it to the builder's preview tilemap
            HiveRegistry.TryGet(builderPlayerId, out var builderEntry);

            builderEntry.PlayerHive.previewTilemap.SetTile(cell, hexRuleTile);

            if (builderPlayerId == localId)
            {
                // The builder is getting feedback for a cell he was trying to build
                if (_paintFrontier.Count == 0) builderEntry.PlayerHive.availableTilemap.ClearAllTiles();

                // Recompute painting frontier
                _paintFrontier.Remove(cell);
                builderEntry.PlayerHive.availableTilemap.SetTile(cell, null);

                foreach (var neighbour in HexGrid.GetNeighbours(cell))
                {
                    var canBeAdded = true;

                    // Check all pending additions for all players
                    foreach (var builderState in _builderStates.Values)
                        if (builderState.PendingAdditions.Contains(neighbour))
                        {
                            canBeAdded = false;
                            break;
                        }

                    if (!canBeAdded) continue;

                    // Check for occupied cells
                    if (!_occupiedCells.Contains(neighbour))
                    {
                        _paintFrontier.Add(neighbour);
                        builderEntry.PlayerHive.availableTilemap.SetTile(neighbour, hexRuleTile);
                    }
                }
            }
            else
            {
                // Someone else has built a cell
                // Update paint frontier / available tilemap if needed
                if (_paintFrontier.Contains(cell) || _playerIdToAvailableCells[currentTargetId].Contains(cell))
                {
                    HiveRegistry.TryGet(localId, out var entry);

                    entry.PlayerHive.availableTilemap.SetTile(cell, null);
                }
            }
        }

        #endregion

        #region Cells Deletion

        public void HandleDeleteInput(Vector3Int hoveredCell)
        {
            var localId = NetworkManager.Singleton.LocalClientId;

            // We can only delete confirmed cells (if not locked) or own pending additions
            var canTryDelete =
                !_lockedCells.Contains(hoveredCell) &&
                (_occupiedCells.Contains(hoveredCell) ||
                 _builderStates[localId].PendingAdditions.Contains(hoveredCell));

            if (canTryDelete) TryDeleteCellServerRpc(hoveredCell);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void TryDeleteCellServerRpc(Vector3Int cell, RpcParams rpcParams = default)
        {
            if (_lockedCells.Contains(cell) || FurnitureEditModeManager.Instance.HasItemOn(cell))
                // Return silently, no changes applied
                return;

            // Check if someone else has that cell already marked for deletion
            foreach (var builderState in _builderStates.Values)
                if (builderState.PendingDeletions.Contains(cell))
                    // Return silently, no changes applied
                    return;

            if (!IsHiveConnectedWithout(cell))
                // Return silently, no changes applied
                return;

            var builderId = rpcParams.Receive.SenderClientId;

            // The cell can be deleted -> notify
            if (_builderStates[builderId].PendingAdditions.Contains(cell))
            {
                _builderStates[builderId].PendingAdditions.Remove(cell);

                RemovePendingAdditionClientRpc(cell, builderId);
            }
            else
            {
                _builderStates[builderId].PendingDeletions.Add(cell);

                MarkPendingDeletionClientRpc(cell, builderId);
            }
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void RemovePendingAdditionClientRpc(Vector3Int cell, ulong builderPlayerId)
        {
            _builderStates[builderPlayerId].PendingAdditions.Remove(cell);

            if (!InEditMode) return;

            var localId = NetworkManager.Singleton.LocalClientId;

            if (!HiveRegistry.TryGet(builderPlayerId, out var builderEntry))
            {
                Debug.LogWarning("[BuildingSystemManager] Builder ID was not found in Registry.");
                return;
            }

            builderEntry.PlayerHive.previewTilemap.SetTile(cell, null);

            if (builderPlayerId == localId)
            {
                ComputePaintFrontier();
                ShowPaintableCells();
            }
            else
            {
                // Someone removed a cell from additions
                // Recompute available tilemap / paint frontier
                foreach (var neighbour in HexGrid.GetNeighbours(cell))
                    if (_builderStates[localId].PendingAdditions.Contains(neighbour) ||
                        (_occupiedCells.Contains(neighbour) &&
                         _cellToPlayerId.TryGetValue(neighbour, out var ownerId) &&
                         ownerId == currentTargetId))
                    {
                        HiveRegistry.TryGet(localId, out var entry);
                        entry.PlayerHive.availableTilemap.SetTile(cell, hexRuleTile);
                    }
            }
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void MarkPendingDeletionClientRpc(Vector3Int cell, ulong builderPlayerId)
        {
            _builderStates[builderPlayerId].PendingDeletions.Add(cell);

            if (!InEditMode) return;

            if (!HiveRegistry.TryGet(builderPlayerId, out var builderEntry))
            {
                Debug.LogWarning("[BuildingSystemManager] Builder ID was not found in Registry.");
                return;
            }

            builderEntry.PlayerHive.deletionTilemap.SetTile(cell, hexRuleTile);

            // Recompute available cells if deleting a cell belonging to target ID
            if (_cellToPlayerId.TryGetValue(cell, out var ownerId) && ownerId == currentTargetId) ShowPaintableCells();
        }

        #region Connectivity Checks

        private bool IsHiveConnectedWithout(Vector3Int cellToRemove)
        {
            // Check merged hive connectivity
            if (!IsConnectedWithout(cellToRemove, BuildDomain(null)))
                return false;

            // Check individual hive connectivity for every player whose cells are neighbors of the candidate
            foreach (var neighbor in HexGrid.GetNeighbours(cellToRemove))
            {
                if (!_cellToPlayerId.TryGetValue(neighbor, out var ownerId)) continue;

                if (!IsConnectedWithout(cellToRemove, BuildDomain(ownerId)))
                    return false;
            }

            return true;
        }

        /// <summary>
        ///     Builds the domain of cells to consider for connectivity checks.
        /// </summary>
        /// <param name="ownerId">ID of the player owning the hive domain. If null, considers the whole merged hive</param>
        /// <returns>The hive domain</returns>
        private HashSet<Vector3Int> BuildDomain(ulong? ownerId)
        {
            var allPendingDeletions = new HashSet<Vector3Int>();
            foreach (var state in _builderStates.Values)
                allPendingDeletions.UnionWith(state.PendingDeletions);

            var domain = new HashSet<Vector3Int>();

            // Add confirmed cells in scope
            foreach (var (cell, playerId) in _cellToPlayerId)
            {
                if (ownerId.HasValue && ownerId.Value != playerId) continue;

                // Exclude pending deletions from domain
                if (!allPendingDeletions.Contains(cell))
                    domain.Add(cell);
            }

            // Add all builders' pending additions targeting the scope
            foreach (var state in _builderStates.Values)
            {
                if (ownerId.HasValue && state.TargetPlayerId != ownerId.Value) continue;
                foreach (var cell in state.PendingAdditions)
                    if (!allPendingDeletions.Contains(cell))
                        domain.Add(cell);
            }

            return domain;
        }

        /// <summary>
        ///     BFS in a domain. Early stop if all targets are reached.
        /// </summary>
        /// <param name="cellToRemove">Cell to be removed that might affect connectivity</param>
        /// <param name="domain">Domain to check connectivity</param>
        /// <returns>If the domain is still connected after removing cellToRemove</returns>
        private bool IsConnectedWithout(Vector3Int cellToRemove, HashSet<Vector3Int> domain)
        {
            var targets = HexGrid.GetNeighbours(cellToRemove)
                .Where(domain.Contains)
                .ToList();

            if (targets.Count <= 1) return true;

            var remaining = new HashSet<Vector3Int>(targets);
            var visited = new HashSet<Vector3Int> { targets[0] };
            var queue = new Queue<Vector3Int>();
            queue.Enqueue(targets[0]);
            remaining.Remove(targets[0]);

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var n in HexGrid.GetNeighbours(cur))
                {
                    if (n == cellToRemove) continue;
                    if (!domain.Contains(n)) continue;
                    remaining.Remove(n);
                    if (remaining.Count == 0) return true;
                    if (visited.Add(n)) queue.Enqueue(n);
                }
            }

            return false;
        }

        #endregion

        #endregion

        #region Confirm Placement

        public void ConfirmPlacement()
        {
            ConfirmPlacementServerRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ConfirmPlacementServerRpc(RpcParams rpcParams = default)
        {
            var builderId = rpcParams.Receive.SenderClientId;

            if (!_builderStates.TryGetValue(builderId, out var state)) return;
            if (state.PendingAdditions.Count == 0 && state.PendingDeletions.Count == 0)
            {
                Debug.Log($"[BuildingSystemManager] Nothing to confirm for builder {builderId}.");
                return;
            }

            ConfirmPlacementClientRpc(builderId);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void ConfirmPlacementClientRpc(ulong builderId)
        {
            if (!_builderStates.TryGetValue(builderId, out var state)) return;

            var clientIsSender = NetworkManager.Singleton.LocalClientId == builderId;

            var deleteCount = state.PendingDeletions.Count;
            var buildCount = state.PendingAdditions.Count;

            // Update HiveData for everyone. Must run first: it looks up who owns each deleted cell in _cellToPlayerId
            UpdateGameData(state.PendingAdditions, state.PendingDeletions, state.TargetPlayerId);

            // Track which tilemaps lose cells so we can check them for splits afterward.
            var affectedTilemaps = new HashSet<Tilemap>();

            foreach (var cell in state.PendingDeletions)
            {
                if (_cellToTilemap.TryGetValue(cell, out var ownerTm))
                {
                    affectedTilemaps.Add(ownerTm);
                    ownerTm.SetTile(cell, null);
                    _cellToTilemap.Remove(cell);
                }

                _cellToPlayerId.Remove(cell);
                _occupiedCells.Remove(cell);
            }

            if (deleteCount > 0) SplitDisconnectedRooms(affectedTilemaps);

            if (buildCount > 0)
            {
                var targetPlayerId = state.TargetPlayerId;

                if (!HiveRegistry.TryGet(targetPlayerId, out var targetEntry))
                {
                    Debug.LogError($"[BuildingSystemManager] Target player {targetPlayerId} not in registry.");
                    return;
                }

                var idx = targetEntry.PlayerHive.roomsParent.childCount;
                var newMap = TilemapFactory.Create(
                    targetEntry.PlayerHive.roomsParent,
                    $"Room_{idx}",
                    0);
                HiveRegistry.RegisterTilemap(newMap, targetPlayerId);
                newMap.color = targetEntry.PlayerHive.TileColor; // tint built tiles by player

                foreach (var cell in state.PendingAdditions)
                {
                    newMap.SetTile(cell, hexRuleTile);
                    _cellToTilemap[cell] = newMap;
                    _cellToPlayerId[cell] = targetPlayerId;
                    _occupiedCells.Add(cell);
                }

                newMap.RefreshAllTiles();
            }

            // Refresh all tilemaps that may have had tiles removed
            foreach (var tm in affectedTilemaps)
                if (tm != null)
                    tm.RefreshAllTiles();

            // Clear Tilemaps
            if (HiveRegistry.TryGet(builderId, out var builderEntry))
            {
                builderEntry.PlayerHive.availableTilemap.ClearAllTiles();
                builderEntry.PlayerHive.previewTilemap.ClearAllTiles();
                builderEntry.PlayerHive.deletionTilemap.ClearAllTiles();
            }

            // Clear builder state
            state.PendingAdditions.Clear();
            state.PendingDeletions.Clear();
            state.TargetPlayerId = builderId;

            if (clientIsSender)
            {
                _paintFrontier.Clear();
                currentTargetId = builderId;
            }

            if (InEditMode)
            {
                // Recompute available cells for all affected players
                ComputeAllPlayersAvailableCells();

                // Refresh visuals for the local player
                ShowPaintableCells();
            }

            Debug.Log($"[BuildingSystemManager] Confirmed for builder {builderId}. " +
                      $"Built: {buildCount}  Deleted: {deleteCount}");

            onHiveChanged?.Invoke();
        }

        private void SplitDisconnectedRooms(HashSet<Tilemap> affectedTilemaps)
        {
            foreach (var tm in affectedTilemaps)
            {
                if (tm == null) continue;

                // Collect all cells still belonging to this tilemap
                var remaining = new HashSet<Vector3Int>();
                foreach (var (cell, cellTm) in _cellToTilemap)
                    if (cellTm == tm)
                        remaining.Add(cell);

                if (remaining.Count == 0)
                {
                    Destroy(tm.gameObject);
                    continue;
                }

                // Find connected components via flood fill
                var components = new List<HashSet<Vector3Int>>();
                var unvisited = new HashSet<Vector3Int>(remaining);

                while (unvisited.Count > 0)
                {
                    var component = FloodFill(remaining, unvisited.First());
                    components.Add(component);
                    unvisited.ExceptWith(component);
                }

                if (components.Count <= 1) continue;

                // Keep the largest component on the original tilemap, split the rest into new tilemaps
                components.Sort((a, b) => b.Count.CompareTo(a.Count));

                // Determine owner for new tilemaps
                HiveRegistry.TryGetOwner(tm, out var ownerId);

                for (var i = 1; i < components.Count; i++)
                {
                    var parent = tm.transform.parent;
                    var newMap = TilemapFactory.Create(parent, $"Room_Split_{i}", 0);
                    HiveRegistry.RegisterTilemap(newMap, ownerId);

                    foreach (var cell in components[i])
                    {
                        tm.SetTile(cell, null);
                        newMap.SetTile(cell, hexRuleTile);
                        _cellToTilemap[cell] = newMap;
                    }

                    newMap.RefreshAllTiles();
                    Debug.Log($"[BuildingSystem] Split room into {newMap.name} ({components[i].Count} cells)");
                }

                tm.RefreshAllTiles();
            }
        }

        private HashSet<Vector3Int> FloodFill(
            HashSet<Vector3Int> domain,
            Vector3Int start)
        {
            var visited = new HashSet<Vector3Int> { start };
            var queue = new Queue<Vector3Int>();
            queue.Enqueue(start);

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var n in HexGrid.GetNeighbours(cur))
                    if (domain.Contains(n) && visited.Add(n))
                        queue.Enqueue(n);
            }

            return visited;
        }

        private void UpdateGameData(HashSet<Vector3Int> additions, HashSet<Vector3Int> deletions, ulong targetId)
        {
            foreach (var kv in HiveRegistry.GetRegistry())
            {
                var hiveData = kv.Value.HiveData;

                if (kv.Key == targetId && additions.Count > 0)
                {
                    HashSet<Vector3Int> newRoom = new();

                    foreach (var addition in additions)
                        newRoom.Add((Vector3Int)HexGrid.AxialToOddQ(HexGrid.OddQToAxial((Vector2Int)addition) -
                                                                    kv.Value.AxialOffset));

                    hiveData.AddRoom(newRoom);
                }

                foreach (var deletion in deletions)
                    if (_cellToPlayerId.TryGetValue(deletion, out var ownerId))
                    {
                        var offset = HiveRegistry.TryGet(ownerId, out var ownerEntry)
                            ? ownerEntry.AxialOffset
                            : Vector2Int.zero;

                        if (ownerId == kv.Key)
                            hiveData.RemoveCell(
                                (Vector3Int)HexGrid.AxialToOddQ(HexGrid.OddQToAxial((Vector2Int)deletion) - offset));
                    }

                if (kv.Key == NetworkManager.LocalClientId)
                {
                    GameManager.Instance.currentGameData.hiveData = hiveData;

                    SaveAndLoadSystem.Service.SaveGameData(GameManager.Instance.currentGameData);
                }
            }
        }

        #endregion

        #region Cancel Placement

        public void CancelPlacement()
        {
            CancelPlacementServerRpc();
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void CancelPlacementServerRpc(RpcParams rpcParams = default)
        {
            var builderId = rpcParams.Receive.SenderClientId;

            if (!_builderStates.TryGetValue(builderId, out var state)) return;
            if (state.PendingAdditions.Count == 0 && state.PendingDeletions.Count == 0)
            {
                Debug.Log($"[BuildingSystemManager] Nothing to cancel for builder {builderId}.");
                return;
            }

            CancelPlacementClientRpc(builderId);
        }

        [Rpc(SendTo.ClientsAndHost)]
        private void CancelPlacementClientRpc(ulong builderId)
        {
            _builderStates[builderId].PendingAdditions.Clear();
            _builderStates[builderId].PendingDeletions.Clear();
            _builderStates[builderId].TargetPlayerId = builderId;

            if (!HiveRegistry.TryGet(builderId, out var builderEntry)) return;

            builderEntry.PlayerHive.availableTilemap.ClearAllTiles();
            builderEntry.PlayerHive.previewTilemap.ClearAllTiles();
            builderEntry.PlayerHive.deletionTilemap.ClearAllTiles();

            // Clear paint frontier for sender builder
            if (NetworkManager.Singleton.LocalClientId == builderId)
            {
                _paintFrontier.Clear();
                currentTargetId = builderId;
            }

            if (InEditMode)
            {
                ComputeAllPlayersAvailableCells();

                ShowPaintableCells();
            }
        }

        #endregion

        #region Build state JSON serialization

        [Serializable]
        public class BuildModeSnapshot
        {
            public List<BuilderEntry> builders = new();
        }

        [Serializable]
        public class BuilderEntry
        {
            public string builderId;
            public string targetId;
            public List<CellEntry> additionCells = new();
            public List<CellEntry> deletionCells = new();
        }

        [Serializable]
        public class CellEntry
        {
            public int x, y, z;
        }

        private string SerializeBuildModeSnapshot()
        {
            var snapshot = new BuildModeSnapshot();
            foreach (var kvp in _builderStates)
            {
                var entry = new BuilderEntry
                {
                    builderId = kvp.Key.ToString(),
                    targetId = kvp.Value.TargetPlayerId.ToString()
                };
                foreach (var cell in kvp.Value.PendingAdditions)
                    entry.additionCells.Add(new CellEntry { x = cell.x, y = cell.y, z = cell.z });
                foreach (var cell in kvp.Value.PendingDeletions)
                    entry.deletionCells.Add(new CellEntry { x = cell.x, y = cell.y, z = cell.z });
                snapshot.builders.Add(entry);
            }

            return JsonUtility.ToJson(snapshot);
        }

        private BuildModeSnapshot DeserializeSnapshot(string json)
        {
            return JsonUtility.FromJson<BuildModeSnapshot>(json);
        }

        #endregion

        #region Edit Mode Manager Interface

        public void OnEditModeEntered()
        {
            // Set up the server-side state, but don't show any tile overlays yet —
            // overlays are managed by OnModeActivated / OnModeDeactivated below.
            if (IsSpawned) EnterEditModeServerRpc();
        }

        public void OnEditModeExited()
        {
            // The user pressed the hammer / E to leave edit mode entirely.
            // Discard pending changes. (CancelPlacementClientRpc clears the overlays
            // and resets pending additions/deletions.)
            if (IsSpawned) ExitEditModeServerRpc();
        }

        public void OnModeActivated()
        {
            ComputeAllPlayersAvailableCells();
            ShowPaintableCells();

            InputManager.Instance.SwitchContext(InputContext.CellEditMode);

            // Show the buildable cells preview ONLY when Cell mode is the active sub-mode.
            // The pending additions/deletions live in _builderStates and are preserved
            // across mode switches, so previewTilemap/deletionTilemap will repaint with
            // any in-progress work the player did before switching away.
            RepaintLocalCellOverlays();
        }

        public void OnModeDeactivated()
        {
            // Player is switching to Furniture / Workbench mode.
            // Hide the cell-mode overlays without clearing the underlying _builderStates,
            // so when they come back to Cell mode the work is still there.
            HideLocalCellOverlays();
            if (!HiveRegistry.TryGet(NetworkManager.Singleton.LocalClientId, out var entry)) return;
            entry.PlayerHive.availableTilemap.ClearAllTiles();
        }

        #endregion
    }
}