using System.Collections.Generic;
using UnityEngine;

public class ObstacleSpawner : MonoBehaviour
{
    [Header("장애물 Prefab")]
    public GameObject obstaclePrefab;

    [Header("장애물 생성 위치")]
    public Transform[] spawnPoints;

    [Header("한 Episode에서 생성할 장애물 수")]
    public int obstacleCount = 3;

    private List<GameObject> spawnedObstacles = new List<GameObject>();

    public void SpawnObstacles()
    {
        // 이전 장애물 제거
        ClearObstacles();

        // SpawnPoint 순서를 랜덤하게 섞음
        List<Transform> availablePoints =
            new List<Transform>(spawnPoints);

        for (int i = 0; i < availablePoints.Count; i++)
        {
            Transform temp = availablePoints[i];

            int randomIndex =
                Random.Range(i, availablePoints.Count);

            availablePoints[i] =
                availablePoints[randomIndex];

            availablePoints[randomIndex] = temp;
        }

        // 지정한 개수만큼 장애물 생성
        int count =
            Mathf.Min(obstacleCount, availablePoints.Count);

        for (int i = 0; i < count; i++)
        {
            Transform point = availablePoints[i];

            GameObject obstacle = Instantiate(
                obstaclePrefab,
                point.position,
                point.rotation
            );

            spawnedObstacles.Add(obstacle);
        }
    }

    public void ClearObstacles()
    {
        foreach (GameObject obstacle in spawnedObstacles)
        {
            if (obstacle != null)
                Destroy(obstacle);
        }

        spawnedObstacles.Clear();
    }
}
